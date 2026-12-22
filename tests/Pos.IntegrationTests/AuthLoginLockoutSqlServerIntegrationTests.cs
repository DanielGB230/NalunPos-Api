using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Pos.Api.Contracts.Requests;
using Pos.Application.Common.Authorization;
using Pos.Application.Common.Interfaces;
using Pos.Domain.Common;
using Pos.Domain.Entities;
using Pos.Domain.Enums;
using Pos.Domain.ValueObjects;
using Pos.Infrastructure.Persistence;
using Pos.Infrastructure.Persistence.Context;
using Pos.Infrastructure.Persistence.Interceptors;
using Pos.IntegrationTests.Fixtures;
using Pos.IntegrationTests.Support;
using Xunit;

namespace Pos.IntegrationTests;

/// <summary>
/// Pruebas de integración reales contra SQL Server del bloqueo progresivo por cuenta
/// y de la verificación de coste equivalente (F1.I.1).
/// </summary>
[Collection("IntegrationTests")]
public class AuthLoginLockoutSqlServerIntegrationTests : IAsyncLifetime
{
    private const int MaxFailedAttempts = 5;
    private const string Password = "LockoutPassword123!";

    private readonly MsSqlTestFixture _fixture;
    private readonly TestTimeProvider _timeProvider = new(DateTimeOffset.UtcNow);
    private WebApplicationFactory<Program> _factory = null!;

    public AuthLoginLockoutSqlServerIntegrationTests(MsSqlTestFixture fixture)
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
                builder.UseSetting("SuperAdminSettings:Email", "superadmin_lockout@test.com");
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
                        ["LoginLockout:BaseLockoutSeconds"] = "1",
                        ["LoginLockout:GrowthFactor"] = "2",
                        ["LoginLockout:MaxLockoutSeconds"] = "4"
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

    [Fact]
    public async Task Login_WithCorrectPassword_AfterThresholdFailures_ShouldReturnUnauthorized()
    {
        var user = await ProvisionTenantUserAsync("lockout");
        using var client = CreateClient("10.241.0.1");

        await SendFailedAttemptsAsync(client, user.Email, MaxFailedAttempts);

        var blocked = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(user.Email, Password));

        Assert.Equal(HttpStatusCode.Unauthorized, blocked.StatusCode);
        var state = await ReadLockoutStateAsync(user.Id);
        Assert.Equal(MaxFailedAttempts, state.FailedAttempts);
        Assert.NotNull(state.LockoutEndUtc);
    }

    [Fact]
    public async Task Login_AfterLockoutExpires_ShouldSucceedAndResetTheCounter()
    {
        var user = await ProvisionTenantUserAsync("expiry");
        using var client = CreateClient("10.241.0.2");

        await SendFailedAttemptsAsync(client, user.Email, MaxFailedAttempts);
        _timeProvider.Advance(TimeSpan.FromSeconds(2));

        var success = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(user.Email, Password));

        Assert.Equal(HttpStatusCode.OK, success.StatusCode);
        var state = await ReadLockoutStateAsync(user.Id);
        Assert.Equal(0, state.FailedAttempts);
        Assert.Null(state.LockoutEndUtc);
    }

    [Fact]
    public async Task SuccessfulLogin_BeforeThreshold_ShouldResetTheCounter()
    {
        var user = await ProvisionTenantUserAsync("reset");
        using var client = CreateClient("10.241.0.3");

        await SendFailedAttemptsAsync(client, user.Email, MaxFailedAttempts - 2);

        var success = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(user.Email, Password));

        Assert.Equal(HttpStatusCode.OK, success.StatusCode);
        var state = await ReadLockoutStateAsync(user.Id);
        Assert.Equal(0, state.FailedAttempts);
        Assert.Null(state.LockoutEndUtc);
    }

    [Fact]
    public async Task SuccessfulLogin_WithoutPreviousLockoutState_ShouldNotWriteTheUserRow()
    {
        var user = await ProvisionTenantUserAsync("no-write");
        // Valor centinela para detectar cualquier escritura (incluido UpdatedAtUtc) sin cambios reales.
        var untouchedUpdatedAtUtc = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        await SetUpdatedAtUtcAsync(user.Id, untouchedUpdatedAtUtc);

        using var client = CreateClient("10.241.0.9");
        var success = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(user.Email, Password));

        Assert.Equal(HttpStatusCode.OK, success.StatusCode);
        var row = await ReadUserRowAsync(user.Id);
        Assert.Equal(0, row.FailedAttempts);
        Assert.Null(row.LockoutEndUtc);
        Assert.Equal(untouchedUpdatedAtUtc, row.UpdatedAtUtc);
    }

    [Fact]
    public async Task SuccessfulLogin_WithPreviousFailedAttempts_ShouldResetAndTouchUpdatedAtUtc()
    {
        var user = await ProvisionTenantUserAsync("reset-write");
        using var client = CreateClient("10.241.0.10");

        await SendFailedAttemptsAsync(client, user.Email, MaxFailedAttempts - 3);

        _timeProvider.Advance(TimeSpan.FromHours(1));
        DateTime expectedUpdatedAtUtc = _timeProvider.GetUtcNow().UtcDateTime;

        var success = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(user.Email, Password));

        Assert.Equal(HttpStatusCode.OK, success.StatusCode);
        var row = await ReadUserRowAsync(user.Id);
        Assert.Equal(0, row.FailedAttempts);
        Assert.Null(row.LockoutEndUtc);
        Assert.Equal(expectedUpdatedAtUtc, row.UpdatedAtUtc);
    }

    [Fact]
    public async Task LockoutDuration_ShouldGrowAndBeCapped()
    {
        var user = await ProvisionTenantUserAsync("growth");
        using var client = CreateClient("10.241.0.4");

        await SendFailedAttemptsAsync(client, user.Email, MaxFailedAttempts);
        Assert.Equal(TimeSpan.FromSeconds(1), await ReadRemainingLockoutAsync(user.Id));

        _timeProvider.Advance(TimeSpan.FromSeconds(2));
        await SendFailedAttemptsAsync(client, user.Email, 1);
        Assert.Equal(TimeSpan.FromSeconds(2), await ReadRemainingLockoutAsync(user.Id));

        _timeProvider.Advance(TimeSpan.FromSeconds(3));
        await SendFailedAttemptsAsync(client, user.Email, 1);
        Assert.Equal(TimeSpan.FromSeconds(4), await ReadRemainingLockoutAsync(user.Id));

        _timeProvider.Advance(TimeSpan.FromSeconds(5));
        await SendFailedAttemptsAsync(client, user.Email, 1);
        Assert.Equal(TimeSpan.FromSeconds(4), await ReadRemainingLockoutAsync(user.Id));
    }

    [Fact]
    public async Task ConcurrentFailedAttempts_ShouldNotLoseIncrements()
    {
        var user = await ProvisionTenantUserAsync("concurrent");
        using var client = CreateClient("10.241.0.5");

        var responses = await Task.WhenAll(Enumerable.Range(0, MaxFailedAttempts - 1).Select(_ =>
            client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(user.Email, "WrongPassword!"))));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode));

        var state = await ReadLockoutStateAsync(user.Id);
        Assert.Equal(MaxFailedAttempts - 1, state.FailedAttempts);
        Assert.Null(state.LockoutEndUtc);
    }

    [Fact]
    public async Task Lockout_ShouldBeAudited_WithoutSensitiveData()
    {
        var user = await ProvisionTenantUserAsync("audit");
        using var client = CreateClient("10.241.0.6");

        await SendFailedAttemptsAsync(client, user.Email, MaxFailedAttempts);

        await using var db = _fixture.CreateDbContext(tenantId: null, isSuperAdmin: true);
        var lockoutAudits = await db.AuditLogs
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(a => a.TableName == "Users" &&
                        a.RecordId == user.Id.ToString() &&
                        a.Action == AuditAction.Update)
            .ToListAsync();

        var audit = Assert.Single(lockoutAudits);
        Assert.Equal(user.TenantId, audit.TenantId);
        Assert.Equal(user.Id, audit.UserId);
        Assert.NotNull(audit.NewValues);
        Assert.Contains("LockoutEndUtc", audit.NewValues, StringComparison.Ordinal);
        Assert.DoesNotContain(user.Email, audit.NewValues, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Password, audit.NewValues, StringComparison.Ordinal);
        Assert.DoesNotContain("PasswordHash", audit.NewValues, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Lockout_ShouldApplyToSuperAdmin()
    {
        var user = await ProvisionSuperAdminAsync("superadmin");
        using var client = CreateClient("10.241.0.7");

        await SendFailedAttemptsAsync(client, user.Email, MaxFailedAttempts);

        var blocked = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(user.Email, Password));

        Assert.Equal(HttpStatusCode.Unauthorized, blocked.StatusCode);
        var state = await ReadLockoutStateAsync(user.Id);
        Assert.Equal(MaxFailedAttempts, state.FailedAttempts);
        Assert.NotNull(state.LockoutEndUtc);
    }

    [Fact]
    public async Task UnknownUser_And_WrongPassword_ShouldReturnTheSameGenericContract()
    {
        var user = await ProvisionTenantUserAsync("enumeration");
        using var client = CreateClient("10.241.0.8");

        var unknown = await client.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest($"does-not-exist-{Guid.NewGuid():N}@empresa.test", "WrongPassword!"));
        var wrongPassword = await client.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest(user.Email, "WrongPassword!"));

        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongPassword.StatusCode);
        Assert.Equal(await ReadProblemCodeAsync(unknown), await ReadProblemCodeAsync(wrongPassword));
        Assert.Equal("Auth.InvalidCredentials", await ReadProblemCodeAsync(unknown));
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

    private static async Task SendFailedAttemptsAsync(HttpClient client, string email, int attempts)
    {
        for (int attempt = 0; attempt < attempts; attempt++)
        {
            var response = await client.PostAsJsonAsync(
                "/api/v1/auth/login",
                new LoginRequest(email, "WrongPassword!"));
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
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

    private async Task<(int FailedAttempts, DateTime? LockoutEndUtc, DateTime? UpdatedAtUtc)> ReadUserRowAsync(Guid userId)
    {
        await using var db = _fixture.CreateDbContext(tenantId: null, isSuperAdmin: true);
        var user = await db.Users
            .IgnoreQueryFilters()
            .AsNoTracking()
            .SingleAsync(u => u.Id == userId);
        return (user.FailedLoginAttempts, user.LockoutEndUtc, user.UpdatedAtUtc);
    }

    private async Task SetUpdatedAtUtcAsync(Guid userId, DateTime updatedAtUtc)
    {
        await using var db = _fixture.CreateDbContext(tenantId: null, isSuperAdmin: true);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE [dbo].[Users]
            SET [UpdatedAtUtc] = {updatedAtUtc}
            WHERE [Id] = {userId};
            """);
    }

    private async Task<TimeSpan> ReadRemainingLockoutAsync(Guid userId)
    {
        var state = await ReadLockoutStateAsync(userId);
        Assert.NotNull(state.LockoutEndUtc);
        return state.LockoutEndUtc!.Value - _timeProvider.GetUtcNow().UtcDateTime;
    }

    private static async Task<string?> ReadProblemCodeAsync(HttpResponseMessage response)
    {
        string json = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(json);
        return document.RootElement.TryGetProperty("code", out var code)
            ? code.GetString()
            : null;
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
            "Lockout",
            prefix,
            TimeProvider.System);
        db.Users.Add(user);

        await db.SaveChangesAsync();
        return new ProvisionedUser(user.Id, tenant.Id, email);
    }

    private async Task<ProvisionedUser> ProvisionSuperAdminAsync(string prefix)
    {
        string unique = Guid.NewGuid().ToString("N")[..10];
        string email = $"{prefix}_{unique}@platform.test";

        using var scope = _factory.Services.CreateScope();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();

        await using var db = _fixture.CreateDbContext(tenantId: null, isSuperAdmin: true);

        var role = await db.Roles
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(r => r.Id == Role.SuperAdminRoleId);
        if (role is null)
        {
            role = Role.CreatePlatformRole(
                Role.SuperAdminRoleId,
                PlatformScope.TenantId,
                PlatformRoles.SuperAdmin,
                "Administrador Global",
                SuperAdminRoleCatalog.Permissions,
                TimeProvider.System);
            db.Roles.Add(role);
        }

        var user = User.Create(
            new Email(email),
            new PasswordHash(hasher.HashPassword(Password)),
            Role.SuperAdminRoleId,
            tenantId: null,
            "Super",
            prefix,
            TimeProvider.System);
        db.Users.Add(user);

        await db.SaveChangesAsync();
        return new ProvisionedUser(user.Id, TenantId: null, email);
    }

    private sealed record ProvisionedUser(Guid Id, Guid? TenantId, string Email);
}
