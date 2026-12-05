using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Pos.Api.Contracts.Requests;
using Pos.Application.Common.Authorization;
using Pos.Domain.Common;
using Pos.Domain.Entities;
using Pos.Domain.ValueObjects;
using Pos.Infrastructure;
using Pos.Infrastructure.Authentication;
using Pos.Infrastructure.Persistence.Context;
using Pos.IntegrationTests.Fixtures;
using Xunit;

namespace Pos.IntegrationTests;

/// <summary>
/// F1.J.0.b: pruebas HTTP de la matriz de autorización, aislamiento multi-tenant, escalada de
/// privilegios y latencia de revocación. Usan la matriz de endpoints representativos y tokens
/// reales (no mocks de autenticación).
/// </summary>
[Collection("IntegrationTests")]
public class AuthorizationHardeningHttpIntegrationTests : IClassFixture<CustomWebApplicationFactory>
{
    private static readonly string[] s_tenantAdminPermissions =
        DefaultTenantRoleCatalog.All
            .Single(definition => definition.Name == TenantRoles.TenantAdmin)
            .Permissions
            .ToArray();

    private readonly CustomWebApplicationFactory _factory;
    private int _ipCounter;

    public AuthorizationHardeningHttpIntegrationTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
    }

    // Endpoints de lectura representativos de la matriz. Se eligen consultas cuyos DTO no
    // materializan tipos propios (owned types) porque el proveedor InMemory de las pruebas
    // HTTP no los soporta; la corrección funcional de esos endpoints se cubre en las pruebas
    // de SQL Server. Lo que aquí se prueba es exclusivamente la capa de autorización.
    public static IEnumerable<object[]> ProtectedReadEndpoints =>
    [
        ["/api/v1/categories", Permissions.Categories.View],
        ["/api/v1/roles", Permissions.Roles.View],
        ["/api/v1/users", Permissions.Users.View],
        ["/api/v1/warehouses", Permissions.Warehouses.View]
    ];

    [Theory]
    [MemberData(nameof(ProtectedReadEndpoints))]
    public async Task ProtectedReadEndpoint_EnforcesTokenAndPermission(string path, string permission)
    {
        // Sin token -> 401.
        using (var anonymous = CreateAnonymousClient())
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(path)).StatusCode);
        }

        var (client, user, token) = await AuthenticatedClientFactory.CreateAuthenticatedClientAsync(
            _factory,
            permissions: [permission]);
        client.Dispose();

        // Token alterado -> 401.
        using (var altered = CreateClientWithToken(token + "x"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await altered.GetAsync(path)).StatusCode);
        }

        // Token expirado -> 401.
        string expired = await CreateExpiredTokenAsync(user);
        using (var expiredClient = CreateClientWithToken(expired))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await expiredClient.GetAsync(path)).StatusCode);
        }

        // Token válido sin el permiso -> 403.
        var (withoutPermission, _, withoutPermissionToken) = await AuthenticatedClientFactory.CreateAuthenticatedClientAsync(
            _factory,
            permissions: []);
        withoutPermission.Dispose();
        using (var forbidden = CreateClientWithToken(withoutPermissionToken))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await forbidden.GetAsync(path)).StatusCode);
        }

        // Token válido con el permiso -> 2xx.
        using (var allowed = CreateClientWithToken(token))
        {
            var response = await allowed.GetAsync(path);
            Assert.True(response.IsSuccessStatusCode, $"{path} devolvió {(int)response.StatusCode}.");
        }
    }

    [Fact]
    public async Task CreateRole_WithPlatformPermission_ReturnsBadRequestAndDoesNotPersist()
    {
        var (client, _, token) = await CreateTenantClientAsync([Permissions.Roles.Create, Permissions.Roles.View]);
        client.Dispose();

        using (var actor = CreateClientWithToken(token))
        {
            var response = await actor.PostAsJsonAsync(
                "/api/v1/roles",
                new CreateRoleRequest("RolPlataforma", null, [Permissions.Platform.Tenants.Update]));

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        using var reader = CreateClientWithToken(token);
        var roles = await reader.GetFromJsonAsync<List<Pos.Application.Roles.DTOs.RoleDto>>("/api/v1/roles");
        Assert.NotNull(roles);
        Assert.DoesNotContain(roles!, role => role.Name == "RolPlataforma");
    }

    [Fact]
    public async Task CreateRole_WithPermissionActorDoesNotOwn_ReturnsForbidden()
    {
        var (client, _, token) = await CreateTenantClientAsync([Permissions.Roles.Create]);
        client.Dispose();

        using var actor = CreateClientWithToken(token);
        var response = await actor.PostAsJsonAsync(
            "/api/v1/roles",
            new CreateRoleRequest("RolAjeno", null, [Permissions.Products.View]));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task CreateUser_WithSuperAdminRole_ReturnsNotFound()
    {
        var (client, _, token) = await CreateTenantClientAsync([Permissions.Users.Create]);
        client.Dispose();

        using var actor = CreateClientWithToken(token);
        var response = await actor.PostAsJsonAsync(
            "/api/v1/users",
            new CreateUserRequest("Ana", "Torres", UniqueEmail(), "Password123!", Role.SuperAdminRoleId));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task CreateUser_WithRoleFromAnotherTenant_ReturnsNotFound()
    {
        var (client, _, token) = await CreateTenantClientAsync([Permissions.Users.Create]);
        client.Dispose();

        Guid foreignRoleId = await SeedRoleAsync(Guid.NewGuid(), [Permissions.Products.View]);

        using var actor = CreateClientWithToken(token);
        var response = await actor.PostAsJsonAsync(
            "/api/v1/users",
            new CreateUserRequest("Ana", "Torres", UniqueEmail(), "Password123!", foreignRoleId));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task CreateUser_WithTenantIdInBody_ReturnsBadRequestProblemDetailsAndDoesNotPersist()
    {
        var (client, actor, token) = await CreateTenantClientAsync([Permissions.Users.Create]);
        client.Dispose();

        Guid tenantId = actor.TenantId!.Value;
        Guid localRoleId = await SeedRoleAsync(tenantId, [Permissions.Users.Create]);
        string email = UniqueEmail();

        // El contrato ya no admite tenantId: el JSON estricto (UnmappedMemberHandling.Disallow)
        // debe rechazar el cuerpo con 400 ProblemDetails sin llegar al handler.
        string json = $$"""
            {
              "firstName": "Ana",
              "lastName": "Torres",
              "email": "{{email}}",
              "password": "Password123!",
              "roleId": "{{localRoleId}}",
              "tenantId": "{{Guid.NewGuid()}}"
            }
            """;

        using var request = CreateClientWithToken(token);
        using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
        var response = await request.PostAsync("/api/v1/users", content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        string body = await response.Content.ReadAsStringAsync();
        Assert.Contains("tenantId", body, StringComparison.OrdinalIgnoreCase);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PosDbContext>();
        bool persisted = await db.Users.IgnoreQueryFilters()
            .AnyAsync(candidate => candidate.Email.Value == email);
        Assert.False(persisted);
    }

    [Fact]
    public async Task UpdateUserRole_ToRoleWithUnheldPermission_ReturnsForbidden()
    {
        var (client, actor, token) = await CreateTenantClientAsync([Permissions.Users.Update]);
        client.Dispose();

        Guid tenantId = actor.TenantId!.Value;
        Guid lowRoleId = await SeedRoleAsync(tenantId, [Permissions.Products.View]);
        Guid targetUserId = await SeedUserAsync(tenantId, lowRoleId);
        Guid highRoleId = await SeedRoleAsync(tenantId, [Permissions.Users.Delete]);

        using var request = CreateClientWithToken(token);
        var response = await request.PatchAsJsonAsync(
            $"/api/v1/users/{targetUserId}/role",
            new UpdateUserRoleRequest(highRoleId));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task UpdateUserRole_OfLastActiveTenantAdmin_ReturnsConflict()
    {
        var permissions = s_tenantAdminPermissions
            .Append(Permissions.Users.Update)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        var (client, actor, token) = await CreateTenantClientAsync(permissions);
        client.Dispose();

        Guid tenantId = actor.TenantId!.Value;
        Guid tenantAdminRoleId = await SeedSystemRoleAsync(tenantId, TenantRoles.TenantAdmin, s_tenantAdminPermissions);
        Guid targetAdminId = await SeedUserAsync(tenantId, tenantAdminRoleId);
        Guid lowerRoleId = await SeedRoleAsync(tenantId, [Permissions.Products.View]);

        using var request = CreateClientWithToken(token);
        var response = await request.PatchAsJsonAsync(
            $"/api/v1/users/{targetAdminId}/role",
            new UpdateUserRoleRequest(lowerRoleId));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task DeactivateUser_OfLastActiveTenantAdmin_ReturnsConflict()
    {
        var (client, actor, token) = await CreateTenantClientAsync([Permissions.Users.Update]);
        client.Dispose();

        Guid tenantId = actor.TenantId!.Value;
        Guid tenantAdminRoleId = await SeedSystemRoleAsync(tenantId, TenantRoles.TenantAdmin, s_tenantAdminPermissions);
        Guid targetAdminId = await SeedUserAsync(tenantId, tenantAdminRoleId);

        using var request = CreateClientWithToken(token);
        var response = await request.PatchAsJsonAsync(
            $"/api/v1/users/{targetAdminId}/status",
            new ChangeStatusRequest(false));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task TenantUser_CannotReadUpdateOrDeactivateUserFromAnotherTenant()
    {
        var (client, actor, token) = await CreateTenantClientAsync(
            [Permissions.Users.View, Permissions.Users.Update, Permissions.Users.Delete]);
        client.Dispose();

        Guid foreignTenantId = Guid.NewGuid();
        Guid foreignRoleId = await SeedRoleAsync(foreignTenantId, [Permissions.Products.View]);
        Guid foreignUserId = await SeedUserAsync(foreignTenantId, foreignRoleId);

        using (var reader = CreateClientWithToken(token))
        {
            Assert.Equal(HttpStatusCode.NotFound, (await reader.GetAsync($"/api/v1/users/{foreignUserId}")).StatusCode);
        }

        using (var updater = CreateClientWithToken(token))
        {
            var response = await updater.PatchAsJsonAsync(
                $"/api/v1/users/{foreignUserId}",
                new UpdateUserRequest("Intruso", "Ajeno", UniqueEmail()));
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        using (var deactivator = CreateClientWithToken(token))
        {
            var response = await deactivator.PatchAsJsonAsync(
                $"/api/v1/users/{foreignUserId}/status",
                new ChangeStatusRequest(false));
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        using (var lister = CreateClientWithToken(token))
        {
            string body = await (await lister.GetAsync("/api/v1/users")).Content.ReadAsStringAsync();
            Assert.DoesNotContain(foreignUserId.ToString(), body, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task TenantToken_CannotAccessPlatformEndpoints()
    {
        var (client, _, token) = await CreateTenantClientAsync([]);
        client.Dispose();

        using var request = CreateClientWithToken(token);
        Assert.Equal(HttpStatusCode.Forbidden, (await request.GetAsync("/api/v1/platform/tenants")).StatusCode);
    }

    [Fact]
    public async Task SuperAdmin_CanAccessPlatformEndpoints()
    {
        var (client, _, _) = await CreateSuperAdminClientAsync();
        using (client)
        {
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/platform/tenants")).StatusCode);
        }
    }

    [Fact]
    public async Task Me_AfterUserDeactivation_ReturnsUnauthorizedImmediately()
    {
        var (client, user, token) = await CreateTenantClientAsync([]);
        client.Dispose();

        using (var before = CreateClientWithToken(token))
        {
            Assert.Equal(HttpStatusCode.OK, (await before.GetAsync("/api/v1/auth/me")).StatusCode);
        }

        await DeactivateUserAsync(user.Id);

        using var after = CreateClientWithToken(token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await after.GetAsync("/api/v1/auth/me")).StatusCode);
    }

    [Fact]
    public async Task RoleChange_TakesEffectImmediatelyForPermissionChecks()
    {
        var (client, user, token) = await CreateTenantClientAsync([]);
        client.Dispose();

        using (var before = CreateClientWithToken(token))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await before.GetAsync("/api/v1/categories")).StatusCode);
        }

        Guid newRoleId = await SeedRoleAsync(user.TenantId!.Value, [Permissions.Categories.View]);
        await ChangeUserRoleAsync(user.Id, newRoleId);

        using var after = CreateClientWithToken(token);
        Assert.Equal(HttpStatusCode.OK, (await after.GetAsync("/api/v1/categories")).StatusCode);
    }

    [Fact]
    public async Task TenantSuspension_RejectsTenantTokenImmediately()
    {
        var (client, tenantUser, tenantToken) = await CreateTenantClientAsync([]);
        client.Dispose();

        using (var before = CreateClientWithToken(tenantToken))
        {
            Assert.Equal(HttpStatusCode.OK, (await before.GetAsync("/api/v1/auth/me")).StatusCode);
        }

        var (superClient, _, _) = await CreateSuperAdminClientAsync();
        using (superClient)
        {
            var response = await superClient.PatchAsJsonAsync(
                $"/api/v1/platform/tenants/{tenantUser.TenantId}/status",
                new ChangeStatusRequest(false));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        using var after = CreateClientWithToken(tenantToken);
        Assert.Equal(HttpStatusCode.Forbidden, (await after.GetAsync("/api/v1/auth/me")).StatusCode);
    }

    private async Task<(HttpClient Client, User User, string Token)> CreateTenantClientAsync(IEnumerable<string> permissions)
    {
        return await AuthenticatedClientFactory.CreateAuthenticatedClientAsync(_factory, permissions: permissions);
    }

    private async Task<(HttpClient Client, User User, string Token)> CreateSuperAdminClientAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PosDbContext>();

        var role = await db.Roles.IgnoreQueryFilters().FirstOrDefaultAsync(r => r.Id == Role.SuperAdminRoleId);
        if (role is null)
        {
            role = Role.CreatePlatformRole(
                Role.SuperAdminRoleId,
                PlatformScope.TenantId,
                PlatformRoles.SuperAdmin,
                "Super Admin",
                SuperAdminRoleCatalog.Permissions,
                TimeProvider.System);
            db.Roles.Add(role);
        }

        var user = User.Create(
            new Email(UniqueEmail()),
            new PasswordHash("hashedPassword"),
            Role.SuperAdminRoleId,
            tenantId: null,
            "Super",
            "Admin",
            TimeProvider.System);
        db.Users.Add(user);
        await db.SaveChangesAsync();

        var configuration = _factory.Services.GetRequiredService<IConfiguration>();
        var generator = new JwtTokenGenerator(
            configuration,
            TimeProvider.System,
            Options.Create(new AccessTokenLifetimeOptions()));
        string token = generator.GenerateToken(user, PlatformRoles.SuperAdmin).Token;

        return (CreateClientWithToken(token), user, token);
    }

    private async Task<string> CreateExpiredTokenAsync(User user)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PosDbContext>();
        var role = await db.Roles.IgnoreQueryFilters().FirstAsync(r => r.Id == user.RoleId);

        var configuration = _factory.Services.GetRequiredService<IConfiguration>();
        var generator = new JwtTokenGenerator(
            configuration,
            new FixedTimeProvider(DateTimeOffset.UtcNow.AddHours(-3)),
            Options.Create(new AccessTokenLifetimeOptions { AccessTokenLifetimeMinutes = 5 }));

        return generator.GenerateToken(user, role.Name).Token;
    }

    private async Task<Guid> SeedRoleAsync(Guid tenantId, IEnumerable<string> permissions)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PosDbContext>();

        var role = Role.Create(
            tenantId,
            $"Role_{Guid.NewGuid():N}"[..16],
            "Rol sembrado para pruebas",
            permissions,
            TimeProvider.System);

        db.Roles.Add(role);
        await db.SaveChangesAsync();
        return role.Id;
    }

    private async Task<Guid> SeedSystemRoleAsync(Guid tenantId, string name, IEnumerable<string> permissions)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PosDbContext>();

        var existing = await db.Roles.IgnoreQueryFilters()
            .FirstOrDefaultAsync(role => role.TenantId == tenantId && role.Name == name);
        if (existing is not null)
        {
            return existing.Id;
        }

        var systemRole = Role.CreateSystemRole(
            tenantId,
            name,
            "Rol de sistema sembrado para pruebas",
            permissions,
            TimeProvider.System);

        db.Roles.Add(systemRole);
        await db.SaveChangesAsync();
        return systemRole.Id;
    }

    private async Task<Guid> SeedUserAsync(Guid tenantId, Guid roleId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PosDbContext>();

        var user = User.Create(
            new Email(UniqueEmail()),
            new PasswordHash("hashedPassword"),
            roleId,
            tenantId,
            "Seed",
            "User",
            TimeProvider.System);

        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user.Id;
    }

    private async Task DeactivateUserAsync(Guid userId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PosDbContext>();

        var user = await db.Users.IgnoreQueryFilters().FirstAsync(candidate => candidate.Id == userId);
        user.Deactivate(TimeProvider.System);
        db.Users.Update(user);
        await db.SaveChangesAsync();
    }

    private async Task ChangeUserRoleAsync(Guid userId, Guid roleId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PosDbContext>();

        var user = await db.Users.IgnoreQueryFilters().FirstAsync(candidate => candidate.Id == userId);
        user.ChangeRole(roleId, TimeProvider.System);
        db.Users.Update(user);
        await db.SaveChangesAsync();
    }

    private HttpClient CreateAnonymousClient()
    {
        var client = _factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        client.DefaultRequestHeaders.Add("X-Forwarded-For", NextIp());
        return client;
    }

    private HttpClient CreateClientWithToken(string token)
    {
        var client = CreateAnonymousClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private string NextIp()
    {
        int count = Interlocked.Increment(ref _ipCounter);
        return $"10.201.{(count >> 8) & 0xFF}.{count & 0xFF}";
    }

    private static string UniqueEmail()
        => $"authz_{Guid.NewGuid():N}@nalunpos.test";

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
