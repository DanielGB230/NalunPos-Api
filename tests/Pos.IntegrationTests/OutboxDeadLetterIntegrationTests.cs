using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Pos.Api.Contracts.Requests;
using Pos.Api.Contracts.Responses;
using Pos.Application.Common.Authorization;
using Pos.Application.Common.Models;
using Pos.Domain.Common;
using Pos.Domain.Entities;
using Pos.Domain.ValueObjects;
using Pos.Infrastructure;
using Pos.Infrastructure.Authentication;
using Pos.Infrastructure.Persistence.Context;
using Pos.Infrastructure.Persistence.Interceptors;
using Pos.Infrastructure.Persistence.Outbox;
using Pos.IntegrationTests.Fixtures;
using Xunit;

namespace Pos.IntegrationTests;

[Collection("IntegrationTests")]
public class OutboxDeadLetterIntegrationTests : IAsyncLifetime
{
    private readonly MsSqlTestFixture _fixture;
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _anonymousClient = null!;

    public OutboxDeadLetterIntegrationTests(MsSqlTestFixture fixture)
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
                builder.UseSetting("SuperAdminSettings:Email", "superadmin_deadletter@test.com");
                builder.UseSetting("SuperAdminSettings:Password", "SuperSecurePassword123!");
                builder.UseSetting("SuperAdminSettings:FirstName", "Super");
                builder.UseSetting("SuperAdminSettings:LastName", "Admin");
                builder.UseSetting("JwtSettings:Secret", "SuperSecretEnterpriseJwtKey_LongEnoughFor256Bits_NalunPos2026!");
                builder.UseSetting("JwtSettings:Issuer", "NalunPosApi");
                builder.UseSetting("JwtSettings:Audience", "NalunPosClients");
                builder.UseSetting("CorsSettings:AllowedOrigins:0", "http://localhost:4200");
                AuthAudienceTestConfiguration.Apply(builder);

                builder.ConfigureTestServices(services =>
                {
                    // Desactivar background services durante pruebas de integración
                    var outboxDescriptor = services.FirstOrDefault(d =>
                        d.ImplementationType == typeof(Pos.Api.BackgroundServices.OutboxProcessorBackgroundService));
                    if (outboxDescriptor != null) services.Remove(outboxDescriptor);

                    var reconciliationDescriptor = services.FirstOrDefault(d =>
                        d.ImplementationType == typeof(Pos.Api.BackgroundServices.InvoiceReconciliationBackgroundService));
                    if (reconciliationDescriptor != null) services.Remove(reconciliationDescriptor);

                    // Reemplazar PosDbContext para que use la base de datos SQL Server del fixture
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

        _anonymousClient = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        _anonymousClient.Dispose();
        await _factory.DisposeAsync();
    }

    private async Task<(HttpClient Client, User User)> CreateClientWithTokenAsync(bool isSuperAdmin, IEnumerable<string>? permissions = null)
    {
        var config = _factory.Services.GetRequiredService<IConfiguration>();
        var accessTokenLifetimeOptions = _factory.Services.GetRequiredService<IOptions<AccessTokenLifetimeOptions>>();
        var generator = new JwtTokenGenerator(config, TimeProvider.System, accessTokenLifetimeOptions);

        User user;
        string roleName;
        if (isSuperAdmin)
        {
            using var db = _fixture.CreateDbContext(null, isSuperAdmin: true);
            var superAdminRole = await db.Roles.IgnoreQueryFilters().FirstOrDefaultAsync(r => r.Id == Role.SuperAdminRoleId);
            if (superAdminRole == null)
            {
                superAdminRole = Role.CreatePlatformRole(
                    Role.SuperAdminRoleId,
                    PlatformScope.TenantId,
                    PlatformRoles.SuperAdmin,
                    "Super Admin",
                    new[] { Permissions.Platform.DeadLetterView, Permissions.Platform.DeadLetterReprocess },
                    TimeProvider.System);
                db.Roles.Add(superAdminRole);
                await db.SaveChangesAsync();
            }
            else
            {
                superAdminRole.SyncSystemPermissions(
                    superAdminRole.Permissions
                        .Concat(new[] { Permissions.Platform.DeadLetterView, Permissions.Platform.DeadLetterReprocess })
                        .Distinct(StringComparer.Ordinal));
                await db.SaveChangesAsync();
            }

            var email = new Email($"superadmin_{Guid.NewGuid():N}"[..20] + "@platform.com");
            user = User.Create(email, new PasswordHash("hashedpass"), Role.SuperAdminRoleId, null, "Super", "Admin", TimeProvider.System);
            roleName = PlatformRoles.SuperAdmin;
            db.Users.Add(user);
            await db.SaveChangesAsync();
        }
        else
        {
            Guid tenantId = Guid.NewGuid();
            using var db = _fixture.CreateDbContext(tenantId, isSuperAdmin: false);
            var role = Role.Create(
                tenantId,
                $"TenantRole_{Guid.NewGuid():N}"[..16],
                "Tenant Role",
                permissions ?? new[] { Permissions.Products.View },
                TimeProvider.System);
            db.Roles.Add(role);
            await db.SaveChangesAsync();

            var email = new Email($"tenantuser_{Guid.NewGuid():N}"[..20] + "@tenant.com");
            user = User.Create(email, new PasswordHash("hashedpass"), role.Id, tenantId, "Regular", "User", TimeProvider.System);
            roleName = role.Name;
            db.Users.Add(user);
            await db.SaveChangesAsync();
        }

        string token = generator.GenerateToken(user, roleName).Token;

        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return (client, user);
    }

    [Fact]
    public async Task DeadLetterEndpoints_WithoutToken_Returns401Unauthorized()
    {
        // 1. Act: GET sin token
        var getResponse = await _anonymousClient.GetAsync("/api/v1/platform/outbox/dead-letter");

        // Assert: 401
        Assert.Equal(HttpStatusCode.Unauthorized, getResponse.StatusCode);

        // 2. Act: POST reproceso sin token
        var postResponse = await _anonymousClient.PostAsJsonAsync("/api/v1/platform/outbox/dead-letter/reprocess",
            new ReprocessDeadLetterMessagesRequest(new[] { Guid.NewGuid() }));

        // Assert: 401
        Assert.Equal(HttpStatusCode.Unauthorized, postResponse.StatusCode);
    }

    [Fact]
    public async Task DeadLetterEndpoints_WhenCalledByRegularTenantUser_Returns403Forbidden()
    {
        // Arrange
        var (tenantClient, _) = await CreateClientWithTokenAsync(isSuperAdmin: false);

        // 1. Act: GET con tenant normal
        var getResponse = await tenantClient.GetAsync("/api/v1/platform/outbox/dead-letter");

        // Assert: 403 Forbidden
        Assert.Equal(HttpStatusCode.Forbidden, getResponse.StatusCode);

        // 2. Act: POST reproceso con tenant normal
        var postResponse = await tenantClient.PostAsJsonAsync("/api/v1/platform/outbox/dead-letter/reprocess",
            new ReprocessDeadLetterMessagesRequest(new[] { Guid.NewGuid() }));

        // Assert: 403 Forbidden
        Assert.Equal(HttpStatusCode.Forbidden, postResponse.StatusCode);
    }

    [Fact]
    public async Task DeadLetterEndpoints_WhenCalledBySuperAdmin_Returns200AndReprocessesMessagesEffectively()
    {
        // 1. Arrange: Sembrar 2 mensajes en estado dead-letter en SQL Server
        using var db = _fixture.CreateDbContext(null, isSuperAdmin: true);
        var now = TimeProvider.System.GetUtcNow();
        var msg1 = OutboxMessage.Create(Guid.NewGuid(), null, "TestIntegrationDeadLetterEvent1", "{\"data\":1}", now);
        msg1.MarkAsDeadLetter("Error crítico 1");
        var msg2 = OutboxMessage.Create(Guid.NewGuid(), null, "TestIntegrationDeadLetterEvent2", "{\"data\":2}", now);
        msg2.MarkAsDeadLetter("Error crítico 2");

        db.OutboxMessages.AddRange(msg1, msg2);
        await db.SaveChangesAsync();

        var (superAdminClient, _) = await CreateClientWithTokenAsync(isSuperAdmin: true);

        // 2. Act: Consultar mensajes dead-letter
        var getResponse = await superAdminClient.GetAsync("/api/v1/platform/outbox/dead-letter");

        // Assert GET: 200 OK y contiene los mensajes creados
        Assert.Equal(HttpStatusCode.OK, getResponse.StatusCode);
        var pagedResponse = await getResponse.Content.ReadFromJsonAsync<PagedResult<DeadLetterMessageResponse>>();
        Assert.NotNull(pagedResponse);
        Assert.Contains(pagedResponse.Items, m => m.Id == msg1.Id);
        Assert.Contains(pagedResponse.Items, m => m.Id == msg2.Id);

        // 3. Act: Reprocesar los mensajes
        var request = new ReprocessDeadLetterMessagesRequest(new[] { msg1.Id, msg2.Id });
        var postResponse = await superAdminClient.PostAsJsonAsync("/api/v1/platform/outbox/dead-letter/reprocess", request);

        // Assert POST: 200 OK con conteo 2
        Assert.Equal(HttpStatusCode.OK, postResponse.StatusCode);
        var reprocessResult = await postResponse.Content.ReadFromJsonAsync<ReprocessDeadLetterMessagesResponse>();
        Assert.NotNull(reprocessResult);
        Assert.Equal(2, reprocessResult.ReprocessedCount);

        // 4. Assert SQL Server: Verificar directamente en base de datos que ya no están en dead-letter
        using var verifyDb = _fixture.CreateDbContext(null, isSuperAdmin: true);
        var reloadedMsg1 = await verifyDb.OutboxMessages.FindAsync(msg1.Id);
        var reloadedMsg2 = await verifyDb.OutboxMessages.FindAsync(msg2.Id);

        Assert.NotNull(reloadedMsg1);
        Assert.False(reloadedMsg1.IsDeadLetter);
        Assert.Equal(0, reloadedMsg1.RetryCount);

        Assert.NotNull(reloadedMsg2);
        Assert.False(reloadedMsg2.IsDeadLetter);
        Assert.Equal(0, reloadedMsg2.RetryCount);
    }

    [Fact]
    public async Task DeadLetterPagination_With130Messages_ReturnsPages1And2CorrectlyWithoutGapsOrDuplicates_AndPageSize101Returns400()
    {
        // 1. Arrange: Sembrar 130 mensajes dead-letter con marcas de tiempo escalonadas
        using var db = _fixture.CreateDbContext(null, isSuperAdmin: true);
        var baseTime = DateTimeOffset.UtcNow.AddHours(-2);
        var seededMessages = new List<OutboxMessage>(130);

        for (int i = 0; i < 130; i++)
        {
            var msg = OutboxMessage.Create(
                Guid.NewGuid(),
                null,
                $"DeadLetterPaginationEvent_{i:D3}",
                $"{{\"itemIndex\":{i}}}",
                baseTime.AddSeconds(i));
            msg.MarkAsDeadLetter($"Deterministic dead-letter reason {i}");
            seededMessages.Add(msg);
        }

        db.OutboxMessages.AddRange(seededMessages);
        await db.SaveChangesAsync();

        var (superAdminClient, _) = await CreateClientWithTokenAsync(isSuperAdmin: true);

        // 2. Act: Consultar Página 1 (size=100)
        var page1Response = await superAdminClient.GetAsync("/api/v1/platform/outbox/dead-letter?pageNumber=1&pageSize=100");
        Assert.Equal(HttpStatusCode.OK, page1Response.StatusCode);
        var page1 = await page1Response.Content.ReadFromJsonAsync<PagedResult<DeadLetterMessageResponse>>();
        Assert.NotNull(page1);
        Assert.Equal(1, page1.PageNumber);
        Assert.Equal(100, page1.PageSize);
        Assert.Equal(100, page1.Items.Count);
        Assert.True(page1.TotalCount >= 130);

        // 3. Act: Consultar Página 2 (size=100)
        var page2Response = await superAdminClient.GetAsync("/api/v1/platform/outbox/dead-letter?pageNumber=2&pageSize=100");
        Assert.Equal(HttpStatusCode.OK, page2Response.StatusCode);
        var page2 = await page2Response.Content.ReadFromJsonAsync<PagedResult<DeadLetterMessageResponse>>();
        Assert.NotNull(page2);
        Assert.Equal(2, page2.PageNumber);
        Assert.Equal(100, page2.PageSize);
        Assert.True(page2.Items.Count >= 30);

        // 4. Assert: Demostrar que entre página 1 y 2 no hay repeticiones ni huecos
        var page1Ids = page1.Items.Select(m => m.Id).ToHashSet();
        var page2Ids = page2.Items.Select(m => m.Id).ToHashSet();
        Assert.Empty(page1Ids.Intersect(page2Ids));

        // Demostrar orden determinista: OccurredOnUtc descendente y Id descendente como desempate
        var combined = page1.Items.Concat(page2.Items).ToList();
        for (int i = 0; i < combined.Count - 1; i++)
        {
            var current = combined[i];
            var next = combined[i + 1];

            var timeComparison = current.OccurredOnUtc.CompareTo(next.OccurredOnUtc);
            if (timeComparison == 0)
            {
                Assert.True(current.Id.CompareTo(next.Id) >= 0,
                    $"Orden determinista violado en empate de fecha: Id {current.Id} debe ser >= {next.Id}");
            }
            else
            {
                Assert.True(timeComparison > 0,
                    $"Orden determinista violado: OccurredOnUtc {current.OccurredOnUtc} debe ser posterior a {next.OccurredOnUtc}");
            }
        }

        // 5. Act & Assert: pageSize=101 devuelve 400 Bad Request (RFC 9457)
        var overLimitResponse = await superAdminClient.GetAsync("/api/v1/platform/outbox/dead-letter?pageNumber=1&pageSize=101");
        Assert.Equal(HttpStatusCode.BadRequest, overLimitResponse.StatusCode);

        var json = await overLimitResponse.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.True(root.TryGetProperty("status", out var statusEl));
        Assert.Equal(400, statusEl.GetInt32());
    }
}
