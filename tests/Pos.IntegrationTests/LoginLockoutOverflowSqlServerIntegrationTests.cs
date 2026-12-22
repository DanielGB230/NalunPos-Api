using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Pos.Api.Contracts.Requests;
using Pos.Application.Common.Interfaces;
using Pos.Domain.Common;
using Pos.Domain.Entities;
using Pos.Domain.ValueObjects;
using Pos.Infrastructure.Persistence;
using Pos.Infrastructure.Persistence.Context;
using Pos.Infrastructure.Persistence.Interceptors;
using Pos.IntegrationTests.Fixtures;
using Pos.IntegrationTests.Support;
using Xunit;

namespace Pos.IntegrationTests;

/// <summary>
/// El contador de fallos y el exponente de crecimiento no están acotados por la política:
/// un contador manipulado en la fila (o alcanzado tras muchos intentos) puede desbordar
/// <c>POWER</c> en SQL Server. Estas pruebas fijan un contador extremo con SQL de prueba y
/// exigen que el login siga devolviendo el 401 genérico con la duración topada.
/// </summary>
[Collection("IntegrationTests")]
public class LoginLockoutOverflowSqlServerIntegrationTests : IAsyncLifetime
{
    private const int MaxFailedAttempts = 5;
    private const int MaxLockoutSeconds = 900;
    private const int BaseLockoutSeconds = 60;
    private const int MaxGrowthFactor = 10;
    private const string Password = "OverflowPassword123!";

    private readonly MsSqlTestFixture _fixture;
    private readonly TestTimeProvider _timeProvider = new(DateTimeOffset.UtcNow);
    private WebApplicationFactory<Program> _factory = null!;

    public LoginLockoutOverflowSqlServerIntegrationTests(MsSqlTestFixture fixture)
    {
        _fixture = fixture;
    }

    public Task InitializeAsync()
    {
        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.UseSetting("ConnectionStrings:DefaultConnection", _fixture.ConnectionString);
                builder.UseSetting("SuperAdminSettings:Email", "superadmin_overflow@test.com");
                builder.UseSetting("SuperAdminSettings:Password", "SuperSecurePass123!");
                builder.UseSetting("SuperAdminSettings:FirstName", "Super");
                builder.UseSetting("SuperAdminSettings:LastName", "Admin");
                builder.UseSetting("JwtSettings:Secret", "SuperSecretEnterpriseJwtKey_LongEnoughFor256Bits_NalunPos2026!");
                builder.UseSetting("JwtSettings:Issuer", "NalunPosApi");
                builder.UseSetting("JwtSettings:Audience", "NalunPosClients");
                builder.UseSetting("CorsSettings:AllowedOrigins:0", "http://localhost:4200");
                AuthAudienceTestConfiguration.Apply(builder);

                builder.ConfigureAppConfiguration((_, config) =>
                {
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:DefaultConnection"] = _fixture.ConnectionString,
                        ["RateLimiting:AuthPolicy:PermitLimit"] = "100",
                        ["RateLimiting:SensitiveOperationsPolicy:PermitLimit"] = "100",
                        ["RateLimiting:GlobalApiPolicy:PermitLimit"] = "200",
                        ["LoginLockout:MaxFailedAttempts"] = MaxFailedAttempts.ToString(CultureInfo.InvariantCulture),
                        ["LoginLockout:BaseLockoutSeconds"] = BaseLockoutSeconds.ToString(CultureInfo.InvariantCulture),
                        ["LoginLockout:GrowthFactor"] = MaxGrowthFactor.ToString(CultureInfo.InvariantCulture),
                        ["LoginLockout:MaxLockoutSeconds"] = MaxLockoutSeconds.ToString(CultureInfo.InvariantCulture)
                    });
                });

                builder.ConfigureTestServices(services =>
                {
                    AuthAudienceTestConfiguration.AddDefaultOrigin(services);
                    services.RemoveAll<TimeProvider>();
                    services.AddSingleton<TimeProvider>(_timeProvider);

                    var outboxDescriptor = services.FirstOrDefault(d =>
                        d.ImplementationType == typeof(Pos.Api.BackgroundServices.OutboxProcessorBackgroundService));
                    if (outboxDescriptor != null) services.Remove(outboxDescriptor);

                    var reconciliationDescriptor = services.FirstOrDefault(d =>
                        d.ImplementationType == typeof(Pos.Api.BackgroundServices.InvoiceReconciliationBackgroundService));
                    if (reconciliationDescriptor != null) services.Remove(reconciliationDescriptor);

                    services.RemoveAll<DbContextOptions<PosDbContext>>();
                    services.RemoveAll<DbContextOptions>();
                    var efConfigs = services
                        .Where(d => d.ServiceType.IsGenericType &&
                                    d.ServiceType.GetGenericTypeDefinition().FullName == "Microsoft.EntityFrameworkCore.Infrastructure.IDbContextOptionsConfiguration`1" &&
                                    d.ServiceType.GetGenericArguments()[0] == typeof(PosDbContext))
                        .ToList();
                    foreach (var d in efConfigs) services.Remove(d);

                    services.AddDbContext<PosDbContext>((provider, options) =>
                    {
                        options.UsePosSqlServer(_fixture.ConnectionString);
                        options.AddPosSaveChangesInterceptors(provider);
                    });
                });
            });

        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _factory.DisposeAsync();
    }

    [Theory]
    [InlineData(1_000_000)]
    [InlineData(2_147_483_646)]
    public async Task FailedAttempt_WithExtremeCounter_ShouldCapLockoutWithoutArithmeticOverflow(int extremeCounter)
    {
        var user = await ProvisionTenantUserAsync("overflow");
        await SetFailedAttemptsAsync(user.Id, extremeCounter);

        using var client = CreateClient($"10.242.{extremeCounter % 250}.9");
        var response = await client.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest(user.Email, "WrongPassword!"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);

        var state = await ReadLockoutStateAsync(user.Id);
        // El exponente queda acotado en el punto de saturación (7 = umbral 5 + 2),
        // por lo que POWER nunca recibe el contador extremo.
        Assert.Equal(MaxFailedAttempts + 2, state.FailedAttempts);
        Assert.NotNull(state.LockoutEndUtc);
        Assert.Equal(
            TimeSpan.FromSeconds(MaxLockoutSeconds),
            state.LockoutEndUtc.Value - _timeProvider.GetUtcNow().UtcDateTime);
    }

    private HttpClient CreateClient(string forwardedFor)
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });
        client.DefaultRequestHeaders.Add("X-Forwarded-For", forwardedFor);
        return client;
    }

    private async Task SetFailedAttemptsAsync(Guid userId, int failedAttempts)
    {
        await using var db = _fixture.CreateDbContext(tenantId: null, isSuperAdmin: true);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE [dbo].[Users]
            SET [FailedLoginAttempts] = {failedAttempts}, [LockoutEndUtc] = NULL
            WHERE [Id] = {userId};
            """);
    }

    private async Task<(int FailedAttempts, DateTime? LockoutEndUtc)> ReadLockoutStateAsync(Guid userId)
    {
        await using var db = _fixture.CreateDbContext(tenantId: null, isSuperAdmin: true);
        var user = await db.Users
            .IgnoreQueryFilters()
            .AsNoTracking()
            .SingleAsync(u => u.Id == userId);
        return (user.FailedLoginAttempts, user.LockoutEndUtc);
    }

    private async Task<ProvisionedUser> ProvisionTenantUserAsync(string prefix)
    {
        string unique = Guid.NewGuid().ToString("N")[..10];
        string email = $"{prefix}_{unique}@empresa.test";

        using var scope = _factory.Services.CreateScope();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();

        await using var db = _fixture.CreateDbContext(tenantId: null, isSuperAdmin: true);

        var tenant = Tenant.Create($"Empresa {prefix} {unique}", $"TAX-{unique}", "USD", TimeProvider.System);
        var activation = tenant.Activate(TimeProvider.System);
        Assert.True(activation.IsSuccess);
        db.Tenants.Add(tenant);

        var role = Role.CreateSystemRole(
            tenant.Id,
            TenantRoles.TenantAdmin,
            "Administrador de tenant",
            null,
            TimeProvider.System);
        db.Roles.Add(role);

        var user = User.Create(
            new Email(email),
            new PasswordHash(hasher.HashPassword(Password)),
            role.Id,
            tenant.Id,
            "Overflow",
            prefix,
            TimeProvider.System);
        db.Users.Add(user);

        await db.SaveChangesAsync();
        return new ProvisionedUser(user.Id, email);
    }

    private sealed record ProvisionedUser(Guid Id, string Email);
}
