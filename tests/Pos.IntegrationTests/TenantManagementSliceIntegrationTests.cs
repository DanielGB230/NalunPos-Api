using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Pos.Api.Contracts.Requests;
using Pos.Application.Authentication.Commands.Login;
using Pos.Domain.Common;
using Pos.Domain.Entities;
using Pos.Infrastructure;
using Pos.Infrastructure.Authentication;
using Pos.Infrastructure.Multitenancy;
using Pos.Infrastructure.Persistence.Context;
using Pos.Infrastructure.Persistence.Seed;
using Pos.IntegrationTests.Fixtures;
using Xunit;

namespace Pos.IntegrationTests;

/// <summary>
/// Pruebas de integración reales contra SQL Server para SLICE T (Gestión de Tenants).
/// Cubren el flujo HTTP funcional (editar nombre, suspender, 403 Tenant.Suspended y reactivar)
/// y el aislamiento obligatorio: un TenantAdmin no puede invocar ni leer/escribir datos de plataforma.
/// </summary>
[Collection("IntegrationTests")]
public class TenantManagementSliceIntegrationTests
{
    private static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly MsSqlTestFixture _fixture;

    public TenantManagementSliceIntegrationTests(MsSqlTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task TenantManagement_FullHttpFlow_EditsNameSuspendsReactivatesAndKeepsTaxIdIntact()
    {
        // Arrange: API real sobre SQL Server con SuperAdmin sembrado
        using var factory = new MsSqlWebApplicationFactory(_fixture.ConnectionString);
        string superAdminToken = await CreateSuperAdminTokenAsync(factory);

        string suffix = Guid.NewGuid().ToString("N")[..8];
        string originalName = $"Empresa Slice T {suffix}";
        string originalTaxId = $"20{Random.Shared.Next(100000000, 999999999)}";
        string adminEmail = $"admin_slice_t_{suffix}@tenant.test";
        const string adminPassword = "InitialSliceTPass2026!Secured";

        using var superAdminClient = CreateClient(factory, superAdminToken);

        // 1. Crear tenant
        var createResponse = await superAdminClient.PostAsJsonAsync(
            "/api/v1/platform/tenants",
            new CreateTenantRequest(originalName, originalTaxId, adminEmail, adminPassword));
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        Guid tenantId = await createResponse.Content.ReadFromJsonAsync<Guid>(s_jsonOptions);
        Assert.NotEqual(Guid.Empty, tenantId);

        // 2. GET por ID (precarga de edición)
        var getByIdResponse = await superAdminClient.GetAsync($"/api/v1/platform/tenants/{tenantId}");
        Assert.Equal(HttpStatusCode.OK, getByIdResponse.StatusCode);
        using (var detail = JsonDocument.Parse(await getByIdResponse.Content.ReadAsStringAsync()))
        {
            Assert.Equal(originalName, detail.RootElement.GetProperty("name").GetString());
            Assert.Equal(originalTaxId, detail.RootElement.GetProperty("documentNumber").GetString());
        }

        // 3. PATCH nombre: 200, nombre actualizado y documento fiscal intacto
        string updatedName = $"{originalName} Renombrada";
        var updateResponse = await superAdminClient.PatchAsJsonAsync(
            $"/api/v1/platform/tenants/{tenantId}",
            new UpdateTenantRequest(updatedName));
        string updateBody = await updateResponse.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, updateResponse.StatusCode);
        using (var updated = JsonDocument.Parse(updateBody))
        {
            Assert.Equal(updatedName, updated.RootElement.GetProperty("name").GetString());
            Assert.Equal(originalTaxId, updated.RootElement.GetProperty("documentNumber").GetString());
        }

        // 4. Nombre inválido (vacío) -> 400 sin alterar el tenant
        var invalidResponse = await superAdminClient.PatchAsJsonAsync(
            $"/api/v1/platform/tenants/{tenantId}",
            new UpdateTenantRequest("   "));
        Assert.Equal(HttpStatusCode.BadRequest, invalidResponse.StatusCode);

        var getAfterInvalidResponse = await superAdminClient.GetAsync($"/api/v1/platform/tenants/{tenantId}");
        Assert.Equal(HttpStatusCode.OK, getAfterInvalidResponse.StatusCode);
        using (var afterInvalid = JsonDocument.Parse(await getAfterInvalidResponse.Content.ReadAsStringAsync()))
        {
            Assert.Equal(updatedName, afterInvalid.RootElement.GetProperty("name").GetString());
            Assert.Equal(originalTaxId, afterInvalid.RootElement.GetProperty("documentNumber").GetString());
        }

        // 5. Activar (PendingProvisioning -> Active) y login del TenantAdmin
        var activateResponse = await superAdminClient.PatchAsJsonAsync(
            $"/api/v1/platform/tenants/{tenantId}/status",
            new ChangeStatusRequest(true));
        Assert.Equal(HttpStatusCode.OK, activateResponse.StatusCode);

        string tenantAdminToken = await LoginAsync(factory, adminEmail, adminPassword);
        using var tenantClient = CreateClient(factory, tenantAdminToken);

        var activeOperation = await tenantClient.GetAsync("/api/v1/users");
        Assert.Equal(HttpStatusCode.OK, activeOperation.StatusCode);

        // 6. Suspender (Active -> Suspended): el MISMO token recibe 403 con code Tenant.Suspended
        var suspendResponse = await superAdminClient.PatchAsJsonAsync(
            $"/api/v1/platform/tenants/{tenantId}/status",
            new ChangeStatusRequest(false));
        Assert.Equal(HttpStatusCode.OK, suspendResponse.StatusCode);

        var suspendedOperation = await tenantClient.GetAsync("/api/v1/users");
        Assert.Equal(HttpStatusCode.Forbidden, suspendedOperation.StatusCode);
        Assert.Equal(TenantAccessPolicy.SuspendedCode, await ReadProblemCodeAsync(suspendedOperation));

        // 7. Reactivar (Suspended -> Active): el mismo tenant vuelve a operar
        var reactivateResponse = await superAdminClient.PatchAsJsonAsync(
            $"/api/v1/platform/tenants/{tenantId}/status",
            new ChangeStatusRequest(true));
        Assert.Equal(HttpStatusCode.OK, reactivateResponse.StatusCode);

        var reactivatedOperation = await tenantClient.GetAsync("/api/v1/users");
        Assert.Equal(HttpStatusCode.OK, reactivatedOperation.StatusCode);
    }

    [Fact]
    public async Task TenantManagement_CrossTenantIsolation_TenantAdminCannotInvokePlatformEndpointsOrTouchAnotherTenant()
    {
        // Arrange: dos tenants reales aprovisionados por el SuperAdmin
        using var factory = new MsSqlWebApplicationFactory(_fixture.ConnectionString);
        string superAdminToken = await CreateSuperAdminTokenAsync(factory);
        using var superAdminClient = CreateClient(factory, superAdminToken);

        var (tenantAId, _, adminAEmail, adminAPassword) = await CreateActiveTenantAsync(superAdminClient, "A");
        var (tenantBId, tenantBName, _, _) = await CreateActiveTenantAsync(superAdminClient, "B");

        // TenantAdmin de A (rol de tenant, sin rol SuperAdmin)
        string tenantAToken = await LoginAsync(factory, adminAEmail, adminAPassword);
        using var tenantAClient = CreateClient(factory, tenantAToken);

        // 1. No puede listar ni leer tenants de la plataforma
        var listResponse = await tenantAClient.GetAsync("/api/v1/platform/tenants");
        Assert.Equal(HttpStatusCode.Forbidden, listResponse.StatusCode);

        var readForeignResponse = await tenantAClient.GetAsync($"/api/v1/platform/tenants/{tenantBId}");
        Assert.Equal(HttpStatusCode.Forbidden, readForeignResponse.StatusCode);

        var readOwnResponse = await tenantAClient.GetAsync($"/api/v1/platform/tenants/{tenantAId}");
        Assert.Equal(HttpStatusCode.Forbidden, readOwnResponse.StatusCode);

        // 2. No puede modificar su propio nombre ni su estado por la vía de plataforma
        var renameOwnResponse = await tenantAClient.PatchAsJsonAsync(
            $"/api/v1/platform/tenants/{tenantAId}",
            new UpdateTenantRequest("Nombre secuestrado"));
        Assert.Equal(HttpStatusCode.Forbidden, renameOwnResponse.StatusCode);

        var suspendOwnResponse = await tenantAClient.PatchAsJsonAsync(
            $"/api/v1/platform/tenants/{tenantAId}/status",
            new ChangeStatusRequest(false));
        Assert.Equal(HttpStatusCode.Forbidden, suspendOwnResponse.StatusCode);

        // 3. No puede leer ni modificar al tenant B
        var renameForeignResponse = await tenantAClient.PatchAsJsonAsync(
            $"/api/v1/platform/tenants/{tenantBId}",
            new UpdateTenantRequest("Nombre secuestrado B"));
        Assert.Equal(HttpStatusCode.Forbidden, renameForeignResponse.StatusCode);

        var suspendForeignResponse = await tenantAClient.PatchAsJsonAsync(
            $"/api/v1/platform/tenants/{tenantBId}/status",
            new ChangeStatusRequest(false));
        Assert.Equal(HttpStatusCode.Forbidden, suspendForeignResponse.StatusCode);

        // 4. El tenant B permanece intacto y activo (el intento cross-tenant no alteró nada)
        var tenantBResponse = await superAdminClient.GetAsync($"/api/v1/platform/tenants/{tenantBId}");
        Assert.Equal(HttpStatusCode.OK, tenantBResponse.StatusCode);
        using (var tenantB = JsonDocument.Parse(await tenantBResponse.Content.ReadAsStringAsync()))
        {
            Assert.Equal(tenantBName, tenantB.RootElement.GetProperty("name").GetString());
            Assert.Equal("Active", tenantB.RootElement.GetProperty("status").GetString());
        }
    }

    private static async Task SeedSuperAdminAsync(MsSqlWebApplicationFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var seeder = scope.ServiceProvider.GetRequiredService<SuperAdminSeeder>();
        await seeder.SeedAsync();
    }

    private static HttpClient CreateClient(MsSqlWebApplicationFactory factory, string bearerToken)
    {
        var client = factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        client.DefaultRequestHeaders.Add("X-Forwarded-For", $"10.90.0.{Random.Shared.Next(1, 250)}");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
        return client;
    }

    private static async Task<string> CreateSuperAdminTokenAsync(MsSqlWebApplicationFactory factory)
    {
        // El token se genera desde el usuario SuperAdmin persistido (no por login con credenciales),
        // para que la prueba no dependa de que otro test de la suite rote la contraseña sembrada.
        await SeedSuperAdminAsync(factory);

        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantSetter>().SetSuperAdmin(true);
        var db = scope.ServiceProvider.GetRequiredService<PosDbContext>();

        var user = await db.Users
            .IgnoreQueryFilters()
            .FirstAsync(u => u.RoleId == Role.SuperAdminRoleId);
        var role = await db.Set<Role>()
            .IgnoreQueryFilters()
            .SingleAsync(r => r.Id == Role.SuperAdminRoleId);

        var configuration = factory.Services.GetRequiredService<IConfiguration>();
        var accessTokenLifetimeOptions = factory.Services.GetRequiredService<IOptions<AccessTokenLifetimeOptions>>();
        var generator = new JwtTokenGenerator(configuration, TimeProvider.System, accessTokenLifetimeOptions);

        return generator.GenerateToken(user, role.Name).Token;
    }

    private static async Task<string> LoginAsync(MsSqlWebApplicationFactory factory, string email, string password)
    {
        using var client = factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });
        client.DefaultRequestHeaders.Add("X-Forwarded-For", $"10.91.0.{Random.Shared.Next(1, 250)}");

        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, password));
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"Login falló para '{email}': {body}");

        var payload = await response.Content.ReadFromJsonAsync<LoginResponse>(s_jsonOptions);
        Assert.NotNull(payload);
        Assert.False(string.IsNullOrWhiteSpace(payload.Token));
        return payload.Token!;
    }

    private static async Task<(Guid TenantId, string Name, string AdminEmail, string AdminPassword)> CreateActiveTenantAsync(
        HttpClient superAdminClient,
        string suffixLabel)
    {
        string suffix = Guid.NewGuid().ToString("N")[..8];
        string name = $"Empresa Aislamiento {suffixLabel} {suffix}";
        string adminEmail = $"admin_iso_{suffixLabel}_{suffix}@tenant.test";
        const string adminPassword = "InitialIsolationPass2026!Secured";

        var createResponse = await superAdminClient.PostAsJsonAsync(
            "/api/v1/platform/tenants",
            new CreateTenantRequest(name, $"TAX-ISO-{suffixLabel}-{suffix}", adminEmail, adminPassword));
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        Guid tenantId = await createResponse.Content.ReadFromJsonAsync<Guid>(s_jsonOptions);

        var activateResponse = await superAdminClient.PatchAsJsonAsync(
            $"/api/v1/platform/tenants/{tenantId}/status",
            new ChangeStatusRequest(true));
        Assert.Equal(HttpStatusCode.OK, activateResponse.StatusCode);

        return (tenantId, name, adminEmail, adminPassword);
    }

    private static async Task<string?> ReadProblemCodeAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.TryGetProperty("code", out var codeElement)
            ? codeElement.GetString()
            : null;
    }
}
