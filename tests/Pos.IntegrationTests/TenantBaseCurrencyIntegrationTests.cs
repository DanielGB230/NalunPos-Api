using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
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
/// SLICE F1.M.1-API: moneda base inmutable del tenant.
/// Pruebas funcionales HTTP contra SQL Server real del aprovisionamiento, validación y
/// lectura por tenant de <c>GET /api/v1/tenant-settings</c>.
/// </summary>
[Collection("IntegrationTests")]
public class TenantBaseCurrencyIntegrationTests
{
    private static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly MsSqlTestFixture _fixture;

    public TenantBaseCurrencyIntegrationTests(MsSqlTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Provisioning_WithValidCurrency_ExposesItInTenantSettings_AndRejectsMissingOrInvalidCurrency()
    {
        using var factory = new MsSqlWebApplicationFactory(_fixture.ConnectionString);
        string superAdminToken = await CreateSuperAdminTokenAsync(factory);
        using var superAdminClient = CreateClient(factory, superAdminToken);

        string suffix = Guid.NewGuid().ToString("N")[..8];

        // 1. Aprovisionar tenant con moneda válida (PEN), activarlo y autenticar a su TenantAdmin.
        string adminEmail = $"admin_pen_{suffix}@tenant.test";
        const string adminPassword = "InitialCurrencyPass2026!Secured";
        var createResponse = await superAdminClient.PostAsJsonAsync(
            "/api/v1/platform/tenants",
            new CreateTenantRequest(
                $"Empresa Moneda {suffix}",
                $"20{Random.Shared.Next(100000000, 999999999)}",
                "PEN",
                adminEmail,
                adminPassword));

        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        Guid tenantId = await createResponse.Content.ReadFromJsonAsync<Guid>(s_jsonOptions);
        Assert.NotEqual(Guid.Empty, tenantId);

        var activateResponse = await superAdminClient.PatchAsJsonAsync(
            $"/api/v1/platform/tenants/{tenantId}/status",
            new ChangeStatusRequest(true));
        Assert.Equal(HttpStatusCode.OK, activateResponse.StatusCode);

        string tenantAdminToken = await LoginAsync(factory, adminEmail, adminPassword);
        using var tenantClient = CreateClient(factory, tenantAdminToken);
        var settingsResponse = await tenantClient.GetAsync("/api/v1/tenant-settings");

        Assert.Equal(HttpStatusCode.OK, settingsResponse.StatusCode);
        using (var settingsJson = JsonDocument.Parse(await settingsResponse.Content.ReadAsStringAsync()))
        {
            Assert.Equal("PEN", settingsJson.RootElement.GetProperty("baseCurrency").GetString());
        }

        // 2. Moneda inválida (no ISO, minúsculas o longitud incorrecta) -> 400 con code estable.
        foreach (string invalidCurrency in new[] { "ZZZ", "usd", "US" })
        {
            string invalidSuffix = Guid.NewGuid().ToString("N")[..8];
            var invalidBody = new CreateTenantRequest(
                $"Empresa Moneda Inválida {invalidSuffix}",
                $"20{Random.Shared.Next(100000000, 999999999)}",
                invalidCurrency,
                $"admin_invalid_{invalidSuffix}@tenant.test",
                "InitialCurrencyPass2026!Secured");

            var invalidResponse = await superAdminClient.PostAsJsonAsync("/api/v1/platform/tenants", invalidBody);
            Assert.Equal(HttpStatusCode.BadRequest, invalidResponse.StatusCode);
            Assert.Equal("Tenant.BaseCurrencyInvalid", await ReadProblemCodeAsync(invalidResponse));
        }

        // 3. Moneda ausente en el JSON -> 400 con code estable.
        string missingSuffix = Guid.NewGuid().ToString("N")[..8];
        string missingJson =
            $$"""
            {
              "name": "Empresa Moneda Ausente {{missingSuffix}}",
              "documentNumber": "20{{Random.Shared.Next(100000000, 999999999)}}",
              "adminEmail": "admin_missing_{{missingSuffix}}@tenant.test",
              "adminPassword": "InitialCurrencyPass2026!Secured"
            }
            """;
        using var missingContent = new StringContent(missingJson, Encoding.UTF8, "application/json");
        var missingResponse = await superAdminClient.PostAsync("/api/v1/platform/tenants", missingContent);

        Assert.Equal(HttpStatusCode.BadRequest, missingResponse.StatusCode);
        Assert.Equal("Tenant.BaseCurrencyRequired", await ReadProblemCodeAsync(missingResponse));
    }

    [Fact]
    public async Task TenantSettings_IsScopedToAuthenticatedTenant_AndTenantBCannotReadCurrencyOfTenantA()
    {
        using var factory = new MsSqlWebApplicationFactory(_fixture.ConnectionString);
        string superAdminToken = await CreateSuperAdminTokenAsync(factory);
        using var superAdminClient = CreateClient(factory, superAdminToken);

        string suffix = Guid.NewGuid().ToString("N")[..8];
        var tenantA = await CreateActiveTenantAsync(superAdminClient, factory, $"A_{suffix}", "PEN");
        var tenantB = await CreateActiveTenantAsync(superAdminClient, factory, $"B_{suffix}", "EUR");

        using var clientA = CreateClient(factory, tenantA.AdminToken);
        using var clientB = CreateClient(factory, tenantB.AdminToken);

        // A ve únicamente su moneda.
        var responseA = await clientA.GetAsync("/api/v1/tenant-settings");
        Assert.Equal(HttpStatusCode.OK, responseA.StatusCode);
        using (var jsonA = JsonDocument.Parse(await responseA.Content.ReadAsStringAsync()))
        {
            Assert.Equal("PEN", jsonA.RootElement.GetProperty("baseCurrency").GetString());
            Assert.Single(jsonA.RootElement.EnumerateObject());
        }

        // B ve únicamente su moneda, nunca la de A, incluso intentando forzar el tenant de A por query.
        var responseB = await clientB.GetAsync($"/api/v1/tenant-settings?tenantId={tenantA.TenantId}");
        Assert.Equal(HttpStatusCode.OK, responseB.StatusCode);
        using (var jsonB = JsonDocument.Parse(await responseB.Content.ReadAsStringAsync()))
        {
            Assert.Equal("EUR", jsonB.RootElement.GetProperty("baseCurrency").GetString());
            Assert.Single(jsonB.RootElement.EnumerateObject());
        }

        // B tampoco puede leer la información del tenant A por la superficie de plataforma.
        var platformResponse = await clientB.GetAsync($"/api/v1/platform/tenants/{tenantA.TenantId}");
        Assert.Equal(HttpStatusCode.Forbidden, platformResponse.StatusCode);
    }

    private static async Task<(Guid TenantId, string AdminToken)> CreateActiveTenantAsync(
        HttpClient superAdminClient,
        MsSqlWebApplicationFactory factory,
        string suffixLabel,
        string baseCurrency)
    {
        string suffix = Guid.NewGuid().ToString("N")[..8];
        string adminEmail = $"admin_{suffixLabel}_{suffix}@tenant.test";
        const string adminPassword = "InitialCurrencyPass2026!Secured";

        var createResponse = await superAdminClient.PostAsJsonAsync(
            "/api/v1/platform/tenants",
            new CreateTenantRequest(
                $"Empresa {suffixLabel} {suffix}",
                $"20{Random.Shared.Next(100000000, 999999999)}",
                baseCurrency,
                adminEmail,
                adminPassword));
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        Guid tenantId = await createResponse.Content.ReadFromJsonAsync<Guid>(s_jsonOptions);
        Assert.NotEqual(Guid.Empty, tenantId);

        var activateResponse = await superAdminClient.PatchAsJsonAsync(
            $"/api/v1/platform/tenants/{tenantId}/status",
            new ChangeStatusRequest(true));
        Assert.Equal(HttpStatusCode.OK, activateResponse.StatusCode);

        string adminToken = await LoginAsync(factory, adminEmail, adminPassword);
        return (tenantId, adminToken);
    }

    private static async Task<string> CreateSuperAdminTokenAsync(MsSqlWebApplicationFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var seeder = scope.ServiceProvider.GetRequiredService<SuperAdminSeeder>();
        await seeder.SeedAsync();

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

    private static async Task<string> LoginAsync(
        MsSqlWebApplicationFactory factory,
        string email,
        string password)
    {
        using var client = CreateClient(factory, bearerToken: null);
        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, password));
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"Login falló para '{email}': {body}");

        var payload = JsonSerializer.Deserialize<LoginResponse>(body, s_jsonOptions);
        Assert.NotNull(payload);
        Assert.False(string.IsNullOrWhiteSpace(payload.Token));
        return payload.Token!;
    }

    private static HttpClient CreateClient(MsSqlWebApplicationFactory factory, string? bearerToken)
    {
        var client = factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        client.DefaultRequestHeaders.Add("X-Forwarded-For", $"10.92.0.{Random.Shared.Next(1, 250)}");
        if (!string.IsNullOrWhiteSpace(bearerToken))
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
        }

        return client;
    }

    private static async Task<string?> ReadProblemCodeAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.TryGetProperty("code", out var codeElement)
            ? codeElement.GetString()
            : null;
    }
}
