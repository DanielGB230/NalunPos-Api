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
using Pos.Application.Common.Interfaces;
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
/// SLICE F1.M.2-API: contrato de producto (moneda base del tenant, unidad, marca,
/// stock inicial atómico y búsqueda por marca). Pruebas HTTP reales contra SQL Server.
/// </summary>
[Collection("IntegrationTests")]
public class ProductContractM2IntegrationTests
{
    private static readonly string[] RequiredPermissions =
    [
        Permissions.Categories.Create,
        Permissions.Products.Create,
        Permissions.Products.View,
        Permissions.Inventory.View,
        Permissions.Inventory.AdjustStock
    ];

    private static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly MsSqlTestFixture _fixture;

    public ProductContractM2IntegrationTests(MsSqlTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task ProductContract_FunctionalHttp_InitialStockBrandAndCurrencyRules()
    {
        using var factory = new MsSqlWebApplicationFactory(_fixture.ConnectionString);
        string superAdminToken = await CreateSuperAdminTokenAsync(factory);
        using var superAdminClient = CreateClient(factory, superAdminToken);

        string suffix = Guid.NewGuid().ToString("N")[..8];
        (Guid tenantId, string adminToken) = await CreateActiveTenantAsync(
            superAdminClient,
            factory,
            $"M2A_{suffix}",
            "PEN");
        using var client = CreateClient(factory, adminToken);

        Guid categoryId = await CreateCategoryAsync(client, $"M2A_{suffix}");
        string brand = $"Marca%_{suffix}";
        string decoyBrand = $"MarcaXY{suffix}";

        // Decoy con marca que colisionaría si el LIKE no escapara '%' y '_'.
        var decoyResponse = await client.PostAsJsonAsync("/api/v1/products", new
        {
            name = $"Decoy {suffix}",
            priceAmount = 1.00m,
            categoryId,
            brand = decoyBrand
        });
        string decoyBody = await decoyResponse.Content.ReadAsStringAsync();
        Assert.True(decoyResponse.StatusCode == HttpStatusCode.Created, decoyBody);

        // 1. Producto con unidad Kg, marca (con espacios para trim) y stock inicial.
        string sku = $"SKU-M2-{suffix}";
        var createResponse = await client.PostAsJsonAsync("/api/v1/products", new
        {
            name = $"Producto M2 {suffix}",
            sku,
            priceAmount = 19.90m,
            costAmount = 10.50m,
            categoryId,
            description = "Producto F1.M.2",
            unitOfMeasure = "Kg",
            brand = $"  {brand}  ",
            initialStock = 12.5m
        });
        string createBody = await createResponse.Content.ReadAsStringAsync();
        Assert.True(createResponse.StatusCode == HttpStatusCode.Created, createBody);

        Guid productId;
        using (var createDoc = JsonDocument.Parse(createBody))
        {
            var root = createDoc.RootElement;
            productId = root.GetProperty("id").GetGuid();
            Assert.Equal("PEN", root.GetProperty("currency").GetString());
            Assert.Equal("Kg", root.GetProperty("unitOfMeasure").GetString());
            Assert.Equal(brand, root.GetProperty("brand").GetString());
        }

        // 2. Moneda del tenant para precio y costo + StockLevel y movimiento en almacén default.
        await using (var scope = await CreateTenantScopeAsync(factory, tenantId))
        {
            var db = scope.ServiceProvider.GetRequiredService<PosDbContext>();
            var product = await db.Products.AsNoTracking().SingleAsync(p => p.Id == productId);
            Assert.Equal("PEN", product.Price.Currency);
            Assert.NotNull(product.Cost);
            Assert.Equal("PEN", product.Cost!.Currency);

            var warehouse = await db.Warehouses.AsNoTracking()
                .SingleAsync(w => w.TenantId == tenantId && w.IsDefault && w.IsActive);
            var stockLevel = await db.Set<StockLevel>().AsNoTracking()
                .SingleOrDefaultAsync(s => s.ProductId == productId && s.WarehouseId == warehouse.Id);
            Assert.NotNull(stockLevel);
            Assert.Equal(tenantId, stockLevel!.TenantId);
            Assert.Equal(12.5m, stockLevel.QuantityAvailable);

            var movement = await db.Set<InventoryMovement>().AsNoTracking()
                .SingleOrDefaultAsync(m => m.ProductId == productId && m.WarehouseId == warehouse.Id);
            Assert.NotNull(movement);
            Assert.Equal(tenantId, movement!.TenantId);
            Assert.Equal(12.5m, movement.Quantity);
            Assert.Equal(Pos.Domain.Enums.InventoryMovementType.Adjustment, movement.MovementType);
        }

        var stockResponse = await client.GetAsync($"/api/v1/inventory/products/{productId}/stock");
        string stockBody = await stockResponse.Content.ReadAsStringAsync();
        Assert.True(stockResponse.StatusCode == HttpStatusCode.OK, stockBody);
        using (var stockDoc = JsonDocument.Parse(stockBody))
        {
            Assert.Equal(12.5m, stockDoc.RootElement.GetProperty("currentStockCalculated").GetDecimal());
        }

        // 3. Búsqueda por marca: solo coincide el producto (el escape evita el decoy).
        var searchResponse = await client.GetAsync(
            $"/api/v1/products?searchTerm={Uri.EscapeDataString(brand)}&pageNumber=1&pageSize=100");
        string searchBody = await searchResponse.Content.ReadAsStringAsync();
        Assert.True(searchResponse.StatusCode == HttpStatusCode.OK, searchBody);
        using (var searchDoc = JsonDocument.Parse(searchBody))
        {
            Assert.Equal(1, searchDoc.RootElement.GetProperty("totalCount").GetInt32());
            Assert.Equal(productId, searchDoc.RootElement.GetProperty("items")[0].GetProperty("id").GetGuid());
        }

        // 4. Fallo forzado: tenant activo sin almacén por defecto no deja producto persistido.
        var (noWarehouseClient, noWarehouseUser, _) = await AuthenticatedClientFactory.CreateAuthenticatedClientAsync(
            factory,
            permissions: RequiredPermissions);
        Guid noWarehouseTenantId = noWarehouseUser.TenantId
            ?? throw new InvalidOperationException("Tenant de fallo forzado requerido.");
        Guid noWarehouseCategoryId = await CreateCategoryAsync(noWarehouseClient, $"M2Fail_{suffix}");
        string failedBrand = $"MarcaSinAlmacen_{suffix}";

        var failedResponse = await noWarehouseClient.PostAsJsonAsync("/api/v1/products", new
        {
            name = $"Producto sin almacén {suffix}",
            priceAmount = 5.00m,
            categoryId = noWarehouseCategoryId,
            brand = failedBrand,
            initialStock = 3m
        });
        string failedBody = await failedResponse.Content.ReadAsStringAsync();
        Assert.True(failedResponse.StatusCode == HttpStatusCode.Conflict, failedBody);
        Assert.Equal("Product.InitialStockWarehouseNotFound", await ReadProblemCodeAsync(failedResponse.Content));

        var failedSearch = await noWarehouseClient.GetAsync(
            $"/api/v1/products?searchTerm={Uri.EscapeDataString(failedBrand)}&pageNumber=1&pageSize=100");
        string failedSearchBody = await failedSearch.Content.ReadAsStringAsync();
        Assert.True(failedSearch.StatusCode == HttpStatusCode.OK, failedSearchBody);
        using (var failedSearchDoc = JsonDocument.Parse(failedSearchBody))
        {
            Assert.Equal(0, failedSearchDoc.RootElement.GetProperty("totalCount").GetInt32());
        }

        await using (var scope = await CreateTenantScopeAsync(factory, noWarehouseTenantId))
        {
            var db = scope.ServiceProvider.GetRequiredService<PosDbContext>();
            Assert.False(await db.Products.AnyAsync(p => p.Brand == failedBrand));
            Assert.False(await db.Set<StockLevel>().AnyAsync());
            Assert.False(await db.Set<InventoryMovement>().AnyAsync());
        }

        // 5. Enviar currency ahora es rechazado por el contrato estricto (400).
        var currencyResponse = await client.PostAsJsonAsync("/api/v1/products", new
        {
            name = $"Producto con currency {suffix}",
            priceAmount = 8.00m,
            currency = "USD",
            categoryId
        });
        string currencyBody = await currencyResponse.Content.ReadAsStringAsync();
        Assert.True(currencyResponse.StatusCode == HttpStatusCode.BadRequest, currencyBody);
        Assert.Equal("application/problem+json", currencyResponse.Content.Headers.ContentType?.MediaType);
        using (var problemDoc = JsonDocument.Parse(currencyBody))
        {
            Assert.Equal(400, problemDoc.RootElement.GetProperty("status").GetInt32());
        }
    }

    [Fact]
    public async Task ProductContract_CrossTenant_HidesProductBrandStockAndKeepsOwnCurrency()
    {
        using var factory = new MsSqlWebApplicationFactory(_fixture.ConnectionString);
        string superAdminToken = await CreateSuperAdminTokenAsync(factory);
        using var superAdminClient = CreateClient(factory, superAdminToken);

        string suffix = Guid.NewGuid().ToString("N")[..8];
        (Guid tenantA, string adminTokenA) = await CreateActiveTenantAsync(
            superAdminClient,
            factory,
            $"M2B_A_{suffix}",
            "PEN");
        (Guid tenantB, string adminTokenB) = await CreateActiveTenantAsync(
            superAdminClient,
            factory,
            $"M2B_B_{suffix}",
            "EUR");

        using var clientA = CreateClient(factory, adminTokenA);
        using var clientB = CreateClient(factory, adminTokenB);

        Guid categoryA = await CreateCategoryAsync(clientA, $"M2B_A_{suffix}");
        string brandA = $"MarcaSoloA_{suffix}";
        var createProductResponse = await clientA.PostAsJsonAsync("/api/v1/products", new
        {
            name = $"Producto A {suffix}",
            priceAmount = 25.00m,
            categoryId = categoryA,
            unitOfMeasure = "Kg",
            brand = brandA,
            initialStock = 7m
        });
        string createBody = await createProductResponse.Content.ReadAsStringAsync();
        Assert.True(createProductResponse.StatusCode == HttpStatusCode.Created, createBody);
        Guid productA;
        using (var createDoc = JsonDocument.Parse(createBody))
        {
            productA = createDoc.RootElement.GetProperty("id").GetGuid();
            Assert.Equal("PEN", createDoc.RootElement.GetProperty("currency").GetString());
        }

        // B no ve el producto de A.
        var foreignProductResponse = await clientB.GetAsync($"/api/v1/products/{productA}");
        Assert.Equal(HttpStatusCode.NotFound, foreignProductResponse.StatusCode);

        // B no encuentra la marca de A en su búsqueda.
        var foreignSearchResponse = await clientB.GetAsync(
            $"/api/v1/products?searchTerm={Uri.EscapeDataString(brandA)}&pageNumber=1&pageSize=100");
        string foreignSearchBody = await foreignSearchResponse.Content.ReadAsStringAsync();
        Assert.True(foreignSearchResponse.StatusCode == HttpStatusCode.OK, foreignSearchBody);
        using (var foreignSearchDoc = JsonDocument.Parse(foreignSearchBody))
        {
            Assert.Equal(0, foreignSearchDoc.RootElement.GetProperty("totalCount").GetInt32());
            Assert.Empty(foreignSearchDoc.RootElement.GetProperty("items").EnumerateArray());
        }

        // B no accede al stock de A ni puede registrar movimientos sobre su producto.
        var foreignStockResponse = await clientB.GetAsync($"/api/v1/inventory/products/{productA}/stock");
        Assert.Equal(HttpStatusCode.NotFound, foreignStockResponse.StatusCode);

        var foreignMovementResponse = await clientB.PostAsJsonAsync("/api/v1/inventory/movements", new
        {
            productId = productA,
            quantity = 1m,
            movementType = "Adjustment"
        });
        Assert.Equal(HttpStatusCode.NotFound, foreignMovementResponse.StatusCode);

        // El stock de A sigue intacto en su tenant.
        await using (var scope = await CreateTenantScopeAsync(factory, tenantA))
        {
            var db = scope.ServiceProvider.GetRequiredService<PosDbContext>();
            var stockLevel = await db.Set<StockLevel>().AsNoTracking()
                .SingleAsync(s => s.ProductId == productA && s.TenantId == tenantA);
            Assert.Equal(7m, stockLevel.QuantityAvailable);
        }

        await using (var scope = await CreateTenantScopeAsync(factory, tenantB))
        {
            var db = scope.ServiceProvider.GetRequiredService<PosDbContext>();
            Assert.False(await db.Products.AnyAsync());
            Assert.False(await db.Set<StockLevel>().AnyAsync());
        }

        // Cada tenant observa y usa su propia moneda base.
        var settingsA = await clientA.GetAsync("/api/v1/tenant-settings");
        string settingsABody = await settingsA.Content.ReadAsStringAsync();
        Assert.True(settingsA.StatusCode == HttpStatusCode.OK, settingsABody);
        using (var docA = JsonDocument.Parse(settingsABody))
        {
            Assert.Equal("PEN", docA.RootElement.GetProperty("baseCurrency").GetString());
        }

        var settingsB = await clientB.GetAsync("/api/v1/tenant-settings");
        string settingsBBody = await settingsB.Content.ReadAsStringAsync();
        Assert.True(settingsB.StatusCode == HttpStatusCode.OK, settingsBBody);
        using (var docB = JsonDocument.Parse(settingsBBody))
        {
            Assert.Equal("EUR", docB.RootElement.GetProperty("baseCurrency").GetString());
        }

        Guid categoryB = await CreateCategoryAsync(clientB, $"M2B_B_{suffix}");
        var createProductBResponse = await clientB.PostAsJsonAsync("/api/v1/products", new
        {
            name = $"Producto B {suffix}",
            priceAmount = 30.00m,
            categoryId = categoryB,
            brand = $"MarcaSoloB_{suffix}"
        });
        string createBbody = await createProductBResponse.Content.ReadAsStringAsync();
        Assert.True(createProductBResponse.StatusCode == HttpStatusCode.Created, createBbody);
        using (var docCreateB = JsonDocument.Parse(createBbody))
        {
            Assert.Equal("EUR", docCreateB.RootElement.GetProperty("currency").GetString());
            Assert.Equal("Unit", docCreateB.RootElement.GetProperty("unitOfMeasure").GetString());
        }
    }

    private static async Task<(Guid TenantId, string AdminToken)> CreateActiveTenantAsync(
        HttpClient superAdminClient,
        MsSqlWebApplicationFactory factory,
        string suffixLabel,
        string baseCurrency)
    {
        string adminEmail = $"admin_{suffixLabel}_{Guid.NewGuid().ToString("N")[..8]}@tenant.test";
        const string adminPassword = "InitialCurrencyPass2026!Secured";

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

        client.DefaultRequestHeaders.Add("X-Forwarded-For", $"10.93.0.{Random.Shared.Next(1, 250)}");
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
