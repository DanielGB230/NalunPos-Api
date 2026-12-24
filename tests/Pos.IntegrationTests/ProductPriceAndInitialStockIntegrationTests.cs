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
using Pos.Application.Common.Authorization;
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
/// SLICE F1.M.5-API: actualización de precio con la moneda base del tenant y
/// permiso de inventario obligatorio para registrar stock inicial.
/// Pruebas HTTP reales contra SQL Server (funcional y aislamiento cross-tenant).
/// </summary>
[Collection("IntegrationTests")]
public class ProductPriceAndInitialStockIntegrationTests
{
    private static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly MsSqlTestFixture _fixture;

    public ProductPriceAndInitialStockIntegrationTests(MsSqlTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task PriceUpdateAndInitialStock_FunctionalHttp_UsesTenantBaseCurrencyAndRequiresAdjustStock()
    {
        using var factory = new MsSqlWebApplicationFactory(_fixture.ConnectionString);
        string superAdminToken = await CreateSuperAdminTokenAsync(factory);
        using var superAdminClient = CreateClient(factory, superAdminToken);

        string suffix = Guid.NewGuid().ToString("N")[..8];
        var tenant = await CreateActiveTenantAsync(superAdminClient, factory, $"M5A_{suffix}", "PEN");
        using var adminClient = CreateClient(factory, tenant.AdminToken);
        Guid categoryId = await CreateCategoryAsync(adminClient, $"M5A_{suffix}");

        // 1. Alta de producto: precio y costo en la moneda base del tenant (PEN).
        var createResponse = await adminClient.PostAsJsonAsync("/api/v1/products", new
        {
            name = $"Producto precio base {suffix}",
            priceAmount = 10.00m,
            categoryId
        });
        string createBody = await createResponse.Content.ReadAsStringAsync();
        Assert.True(createResponse.StatusCode == HttpStatusCode.Created, createBody);
        Guid productId;
        using (var createDoc = JsonDocument.Parse(createBody))
        {
            productId = createDoc.RootElement.GetProperty("id").GetGuid();
            Assert.Equal("PEN", createDoc.RootElement.GetProperty("currency").GetString());
            Assert.Equal("PRD-000001", createDoc.RootElement.GetProperty("sku").GetString());
        }

        // 2. PATCH precio sin currency: usa la moneda base del tenant.
        var updateResponse = await adminClient.PatchAsJsonAsync(
            $"/api/v1/products/{productId}/price",
            new { priceAmount = 25.50m });
        string updateBody = await updateResponse.Content.ReadAsStringAsync();
        Assert.True(updateResponse.StatusCode == HttpStatusCode.OK, updateBody);
        using (var updateDoc = JsonDocument.Parse(updateBody))
        {
            Assert.Equal(25.50m, updateDoc.RootElement.GetProperty("priceAmount").GetDecimal());
            Assert.Equal("PEN", updateDoc.RootElement.GetProperty("currency").GetString());
        }

        await using (var scope = await CreateTenantScopeAsync(factory, tenant.TenantId))
        {
            var db = scope.ServiceProvider.GetRequiredService<PosDbContext>();
            var product = await db.Products.AsNoTracking().SingleAsync(p => p.Id == productId);
            Assert.Equal(25.50m, product.Price.Amount);
            Assert.Equal("PEN", product.Price.Currency);
        }

        // 3. Enviar currency en PATCH precio es rechazado por el contrato JSON estricto (400)
        //    y no modifica el precio persistido.
        var currencyResponse = await adminClient.PatchAsJsonAsync(
            $"/api/v1/products/{productId}/price",
            new { priceAmount = 99.00m, currency = "USD" });
        string currencyBody = await currencyResponse.Content.ReadAsStringAsync();
        Assert.True(currencyResponse.StatusCode == HttpStatusCode.BadRequest, currencyBody);
        Assert.Equal("application/problem+json", currencyResponse.Content.Headers.ContentType?.MediaType);

        await using (var scope = await CreateTenantScopeAsync(factory, tenant.TenantId))
        {
            var db = scope.ServiceProvider.GetRequiredService<PosDbContext>();
            var product = await db.Products.AsNoTracking().SingleAsync(p => p.Id == productId);
            Assert.Equal(25.50m, product.Price.Amount);
            Assert.Equal("PEN", product.Price.Currency);
        }

        // 4. Usuario con Products.Create pero SIN Inventory.AdjustStock:
        //    el stock inicial se rechaza con 403 y no persiste producto, stock, movimiento ni SKU.
        var (restrictedClient, _, _) = await AuthenticatedClientFactory.CreateAuthenticatedClientAsync(
            factory,
            tenantId: tenant.TenantId,
            permissions:
            [
                Permissions.Products.Create,
                Permissions.Products.View,
                Permissions.Products.Update
            ]);

        int productsBefore;
        long? sequenceBefore;
        await using (var scope = await CreateTenantScopeAsync(factory, tenant.TenantId))
        {
            var db = scope.ServiceProvider.GetRequiredService<PosDbContext>();
            productsBefore = await db.Products.CountAsync();
            sequenceBefore = await db.TenantSequences.Select(s => (long?)s.LastValue).SingleOrDefaultAsync();
        }

        var forbiddenResponse = await restrictedClient.PostAsJsonAsync("/api/v1/products", new
        {
            name = $"Producto sin permiso stock {suffix}",
            priceAmount = 5.00m,
            categoryId,
            initialStock = 3m
        });
        string forbiddenBody = await forbiddenResponse.Content.ReadAsStringAsync();
        Assert.True(forbiddenResponse.StatusCode == HttpStatusCode.Forbidden, forbiddenBody);
        Assert.Equal("Product.InitialStockForbidden", await ReadProblemCodeAsync(forbiddenResponse.Content));

        await using (var scope = await CreateTenantScopeAsync(factory, tenant.TenantId))
        {
            var db = scope.ServiceProvider.GetRequiredService<PosDbContext>();
            Assert.Equal(productsBefore, await db.Products.CountAsync());
            Assert.False(await db.Products.AnyAsync(p => p.Name == $"Producto sin permiso stock {suffix}"));
            Assert.Equal(0, await db.Set<StockLevel>().CountAsync());
            Assert.Equal(0, await db.Set<InventoryMovement>().CountAsync());
            long? sequenceAfter = await db.TenantSequences.Select(s => (long?)s.LastValue).SingleOrDefaultAsync();
            Assert.Equal(sequenceBefore, sequenceAfter);
        }

        // 5. El mismo usuario sin Inventory.AdjustStock sí crea sin stock inicial, y el SKU
        //    continúa en el siguiente valor (el rechazo no consumió el contador).
        var allowedResponse = await restrictedClient.PostAsJsonAsync("/api/v1/products", new
        {
            name = $"Producto sin stock inicial {suffix}",
            priceAmount = 6.00m,
            categoryId
        });
        string allowedBody = await allowedResponse.Content.ReadAsStringAsync();
        Assert.True(allowedResponse.StatusCode == HttpStatusCode.Created, allowedBody);
        using (var allowedDoc = JsonDocument.Parse(allowedBody))
        {
            Assert.Equal("PRD-000002", allowedDoc.RootElement.GetProperty("sku").GetString());
            Assert.Equal("PEN", allowedDoc.RootElement.GetProperty("currency").GetString());
        }

        await using (var scope = await CreateTenantScopeAsync(factory, tenant.TenantId))
        {
            var db = scope.ServiceProvider.GetRequiredService<PosDbContext>();
            Assert.Equal(productsBefore + 1, await db.Products.CountAsync());
            Assert.Equal(0, await db.Set<StockLevel>().CountAsync());
            Assert.Equal(0, await db.Set<InventoryMovement>().CountAsync());
            Assert.Equal(2, await db.TenantSequences.Select(s => s.LastValue).SingleAsync());
        }
    }

    [Fact]
    public async Task PriceUpdateAndInitialStock_CrossTenant_UsesOwnBaseCurrencyAndIsolatesResources()
    {
        using var factory = new MsSqlWebApplicationFactory(_fixture.ConnectionString);
        string superAdminToken = await CreateSuperAdminTokenAsync(factory);
        using var superAdminClient = CreateClient(factory, superAdminToken);

        string suffix = Guid.NewGuid().ToString("N")[..8];
        var tenantA = await CreateActiveTenantAsync(superAdminClient, factory, $"M5B_A_{suffix}", "PEN");
        var tenantB = await CreateActiveTenantAsync(superAdminClient, factory, $"M5B_B_{suffix}", "EUR");
        Assert.NotEqual(tenantA.TenantId, tenantB.TenantId);

        using var clientA = CreateClient(factory, tenantA.AdminToken);
        using var clientB = CreateClient(factory, tenantB.AdminToken);

        Guid categoryA = await CreateCategoryAsync(clientA, $"M5B_A_{suffix}");
        Guid categoryB = await CreateCategoryAsync(clientB, $"M5B_B_{suffix}");

        Guid productA = await CreateProductAsync(clientA, $"Producto A {suffix}", 10.00m, categoryA, "PEN");
        Guid productB = await CreateProductAsync(clientB, $"Producto B {suffix}", 20.00m, categoryB, "EUR");

        // 1. Cada tenant actualiza su precio con SU moneda base.
        await UpdatePriceAsync(clientA, productA, 15.00m, expectedCurrency: "PEN", forbiddenCurrency: "EUR");
        await UpdatePriceAsync(clientB, productB, 25.00m, expectedCurrency: "EUR", forbiddenCurrency: "PEN");

        // 2. A no puede actualizar el precio del producto de B (404) ni verlo; B viceversa.
        var foreignUpdateA = await clientA.PatchAsJsonAsync(
            $"/api/v1/products/{productB}/price",
            new { priceAmount = 999.00m });
        string foreignUpdateABody = await foreignUpdateA.Content.ReadAsStringAsync();
        Assert.True(foreignUpdateA.StatusCode == HttpStatusCode.NotFound, foreignUpdateABody);
        Assert.Equal("Product.NotFound", await ReadProblemCodeAsync(foreignUpdateA.Content));

        var foreignUpdateB = await clientB.PatchAsJsonAsync(
            $"/api/v1/products/{productA}/price",
            new { priceAmount = 888.00m });
        string foreignUpdateBBody = await foreignUpdateB.Content.ReadAsStringAsync();
        Assert.True(foreignUpdateB.StatusCode == HttpStatusCode.NotFound, foreignUpdateBBody);
        Assert.Equal("Product.NotFound", await ReadProblemCodeAsync(foreignUpdateB.Content));

        Assert.Equal(HttpStatusCode.NotFound, (await clientA.GetAsync($"/api/v1/products/{productB}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.GetAsync($"/api/v1/products/{productA}")).StatusCode);

        // 3. El stock inicial sin Inventory.AdjustStock se rechaza en A sin tocar ningún tenant.
        var (restrictedA, _, _) = await AuthenticatedClientFactory.CreateAuthenticatedClientAsync(
            factory,
            tenantId: tenantA.TenantId,
            permissions: [Permissions.Products.Create, Permissions.Products.View]);

        var forbiddenResponse = await restrictedA.PostAsJsonAsync("/api/v1/products", new
        {
            name = $"Producto A sin permiso {suffix}",
            priceAmount = 4.00m,
            categoryId = categoryA,
            initialStock = 2m
        });
        string forbiddenBody = await forbiddenResponse.Content.ReadAsStringAsync();
        Assert.True(forbiddenResponse.StatusCode == HttpStatusCode.Forbidden, forbiddenBody);
        Assert.Equal("Product.InitialStockForbidden", await ReadProblemCodeAsync(forbiddenResponse.Content));

        // 4. Cada tenant conserva sus productos, precios en su moneda y sin stock inicial.
        await AssertTenantStateAsync(factory, tenantA.TenantId, productA, 15.00m, "PEN", expectedProducts: 1);
        await AssertTenantStateAsync(factory, tenantB.TenantId, productB, 25.00m, "EUR", expectedProducts: 1);
    }

    private static async Task UpdatePriceAsync(
        HttpClient client,
        Guid productId,
        decimal newPrice,
        string expectedCurrency,
        string forbiddenCurrency)
    {
        var response = await client.PatchAsJsonAsync(
            $"/api/v1/products/{productId}/price",
            new { priceAmount = newPrice });
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        using (var doc = JsonDocument.Parse(body))
        {
            Assert.Equal(newPrice, doc.RootElement.GetProperty("priceAmount").GetDecimal());
            Assert.Equal(expectedCurrency, doc.RootElement.GetProperty("currency").GetString());
        }

        var rejected = await client.PatchAsJsonAsync(
            $"/api/v1/products/{productId}/price",
            new { priceAmount = newPrice + 1m, currency = forbiddenCurrency });
        string rejectedBody = await rejected.Content.ReadAsStringAsync();
        Assert.True(rejected.StatusCode == HttpStatusCode.BadRequest, rejectedBody);
        Assert.Equal("application/problem+json", rejected.Content.Headers.ContentType?.MediaType);
    }

    private static async Task<Guid> CreateProductAsync(
        HttpClient client,
        string name,
        decimal priceAmount,
        Guid categoryId,
        string expectedCurrency)
    {
        var response = await client.PostAsJsonAsync("/api/v1/products", new
        {
            name,
            priceAmount,
            categoryId
        });
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, body);
        using var doc = JsonDocument.Parse(body);
        Assert.Equal(expectedCurrency, doc.RootElement.GetProperty("currency").GetString());
        return doc.RootElement.GetProperty("id").GetGuid();
    }

    private static async Task AssertTenantStateAsync(
        MsSqlWebApplicationFactory factory,
        Guid tenantId,
        Guid productId,
        decimal expectedPrice,
        string expectedCurrency,
        int expectedProducts)
    {
        await using var scope = await CreateTenantScopeAsync(factory, tenantId);
        var db = scope.ServiceProvider.GetRequiredService<PosDbContext>();
        Assert.Equal(expectedProducts, await db.Products.CountAsync());
        var product = await db.Products.AsNoTracking().SingleAsync(p => p.Id == productId);
        Assert.Equal(expectedPrice, product.Price.Amount);
        Assert.Equal(expectedCurrency, product.Price.Currency);
        Assert.Equal(0, await db.Set<StockLevel>().CountAsync());
        Assert.Equal(0, await db.Set<InventoryMovement>().CountAsync());
    }

    private static async Task<(Guid TenantId, string AdminToken)> CreateActiveTenantAsync(
        HttpClient superAdminClient,
        MsSqlWebApplicationFactory factory,
        string suffixLabel,
        string baseCurrency)
    {
        string adminEmail = $"admin_{suffixLabel}_{Guid.NewGuid().ToString("N")[..8]}@tenant.test";
        const string adminPassword = "PriceStockPass2026!Secured";

        var createResponse = await superAdminClient.PostAsJsonAsync(
            "/api/v1/platform/tenants",
            new CreateTenantRequest(
                $"Empresa {suffixLabel}",
                $"20{Random.Shared.Next(100000000, 999999999)}",
                baseCurrency,
                adminEmail,
                adminPassword));
        string createBody = await createResponse.Content.ReadAsStringAsync();
        Assert.True(createResponse.StatusCode == HttpStatusCode.Created, createBody);
        Guid tenantId = JsonSerializer.Deserialize<Guid>(createBody, s_jsonOptions);
        Assert.NotEqual(Guid.Empty, tenantId);

        var activateResponse = await superAdminClient.PatchAsJsonAsync(
            $"/api/v1/platform/tenants/{tenantId}/status",
            new ChangeStatusRequest(true));
        string activateBody = await activateResponse.Content.ReadAsStringAsync();
        Assert.True(activateResponse.StatusCode == HttpStatusCode.OK, activateBody);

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

    private static async Task<AsyncServiceScope> CreateTenantScopeAsync(
        MsSqlWebApplicationFactory factory,
        Guid tenantId)
    {
        AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantSetter>().SetTenantId(tenantId);
        await Task.CompletedTask;
        return scope;
    }

    private static async Task<Guid> CreateCategoryAsync(HttpClient client, string suffix)
    {
        var response = await client.PostAsJsonAsync("/api/v1/categories", new
        {
            name = $"Cat_{suffix}_{Guid.NewGuid().ToString("N")[..6]}",
            description = $"Categoría {suffix}"
        });
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, body);
        using var document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty("id").GetGuid();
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

        client.DefaultRequestHeaders.Add("X-Forwarded-For", $"10.95.0.{Random.Shared.Next(1, 250)}");
        if (!string.IsNullOrWhiteSpace(bearerToken))
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
        }

        return client;
    }

    private static async Task<string?> ReadProblemCodeAsync(HttpContent content)
    {
        using var document = JsonDocument.Parse(await content.ReadAsStringAsync());
        return document.RootElement.TryGetProperty("code", out var codeElement)
            ? codeElement.GetString()
            : null;
    }
}
