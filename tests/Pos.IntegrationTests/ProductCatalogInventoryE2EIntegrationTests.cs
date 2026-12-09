using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pos.Application.Common.Authorization;
using Pos.Application.IntegrationEvents.Contracts.V1;
using Pos.Domain.Common;
using Pos.Domain.Entities;
using Pos.Domain.ValueObjects;
using Pos.Infrastructure.Multitenancy;
using Pos.Infrastructure.Persistence.Context;
using Pos.IntegrationTests.Fixtures;
using Xunit;
using Xunit.Abstractions;

namespace Pos.IntegrationTests;

/// <summary>
/// Pruebas de integración reales contra SQL Server para SLICE 1 (Catálogo de Productos + Stock Inicial).
/// Cubren el flujo HTTP completo (producto → movimiento de inventario → stock/Kardex/Outbox)
/// y el aislamiento cross-tenant incluyendo el índice único (TenantId, Sku).
/// </summary>
[Collection("IntegrationTests")]
public class ProductCatalogInventoryE2EIntegrationTests
{
    private static readonly string[] RequiredPermissions =
    [
        Permissions.Categories.Create,
        Permissions.Products.Create,
        Permissions.Products.View,
        Permissions.Inventory.View,
        Permissions.Inventory.AdjustStock
    ];

    private static readonly JsonSerializerOptions s_jsonOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly MsSqlTestFixture _fixture;
    private readonly ITestOutputHelper _output;

    public ProductCatalogInventoryE2EIntegrationTests(MsSqlTestFixture fixture, ITestOutputHelper output)
    {
        _fixture = fixture;
        _output = output;
    }

    [Fact]
    public async Task ProductCatalogInitialStock_FullHttpE2E_PersistsStockKardexAndOutboxInSameTransaction()
    {
        // Arrange
        using var factory = new MsSqlWebApplicationFactory(_fixture.ConnectionString);
        var (client, user, _) = await AuthenticatedClientFactory.CreateAuthenticatedClientAsync(
            factory,
            permissions: RequiredPermissions);
        Guid tenantId = user.TenantId ?? throw new InvalidOperationException("El usuario de prueba debe pertenecer a un tenant.");

        Guid warehouseId = await SeedWarehouseAsync(factory, tenantId);
        _output.WriteLine($"[E2E] tenant={tenantId} warehouse={warehouseId}");

        // 1. Categoría real vía HTTP
        var categoryResponse = await client.PostAsJsonAsync("/api/v1/categories", new
        {
            name = $"Catálogo E2E {Guid.NewGuid():N}"[..30],
            description = "Categoría del flujo E2E de SLICE 1"
        });
        string categoryBody = await categoryResponse.Content.ReadAsStringAsync();
        categoryResponse.StatusCode.Should().Be(HttpStatusCode.Created, because: $"categoría: {categoryBody}");
        Guid categoryId = ReadId(categoryBody);

        // 2. Producto real vía HTTP (el comando ya NO acepta stock inicial)
        string sku = $"SKU-{Guid.NewGuid():N}"[..20];
        object productPayload = new
        {
            name = $"Producto E2E {Guid.NewGuid():N}"[..40],
            sku,
            priceAmount = 12.75m,
            currency = "USD",
            categoryId,
            description = "Producto creado por la prueba E2E de SLICE 1"
        };

        var productResponse = await client.PostAsJsonAsync("/api/v1/products", productPayload);
        string productBody = await productResponse.Content.ReadAsStringAsync();
        productResponse.StatusCode.Should().Be(HttpStatusCode.Created, because: $"producto: {productBody}");
        Guid productId = ReadId(productBody);
        _output.WriteLine($"[E2E] product={productId} sku={sku}");

        // 2.b El índice único (TenantId, Sku) debe rechazar un SKU duplicado dentro del mismo tenant.
        var duplicateResponse = await client.PostAsJsonAsync("/api/v1/products", new
        {
            name = $"Producto Duplicado {Guid.NewGuid():N}"[..40],
            sku,
            priceAmount = 1.00m,
            currency = "USD",
            categoryId
        });
        duplicateResponse.StatusCode.Should().Be(HttpStatusCode.Conflict);

        // 3. Stock inicial vía el caso de uso de Inventario (nunca por Products)
        var movementResponse = await client.PostAsJsonAsync("/api/v1/inventory/movements", new
        {
            productId,
            warehouseId,
            quantity = 25m,
            movementType = "Adjustment",
            notes = "Stock inicial del flujo E2E"
        });
        string movementBody = await movementResponse.Content.ReadAsStringAsync();
        movementResponse.StatusCode.Should().Be(HttpStatusCode.Created, because: $"movimiento: {movementBody}");
        Guid movementId = ReadId(movementBody);

        // 4. El stock consultado por API refleja el movimiento
        var stockResponse = await client.GetAsync($"/api/v1/inventory/products/{productId}/stock");
        string stockBody = await stockResponse.Content.ReadAsStringAsync();
        stockResponse.StatusCode.Should().Be(HttpStatusCode.OK, because: stockBody);
        using (var stockDoc = JsonDocument.Parse(stockBody))
        {
            stockDoc.RootElement.GetProperty("currentStockCalculated").GetDecimal().Should().Be(25m);
        }

        // 5. El Kardex contiene exactamente el movimiento registrado
        var historyResponse = await client.GetAsync($"/api/v1/inventory/products/{productId}/movements?pageNumber=1&pageSize=10");
        string historyBody = await historyResponse.Content.ReadAsStringAsync();
        historyResponse.StatusCode.Should().Be(HttpStatusCode.OK, because: historyBody);
        using (var historyDoc = JsonDocument.Parse(historyBody))
        {
            var items = historyDoc.RootElement.GetProperty("items");
            items.GetArrayLength().Should().Be(1);
            items[0].GetProperty("id").GetGuid().Should().Be(movementId);
            items[0].GetProperty("quantity").GetDecimal().Should().Be(25m);
            items[0].GetProperty("movementTypeName").GetString().Should().Be("Adjustment");
        }

        // 6. StockLevel + InventoryMovement + OutboxMessages en la MISMA transacción
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantSetter>().SetTenantId(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<PosDbContext>();

        var stockLevel = await db.Set<StockLevel>()
            .AsNoTracking()
            .SingleOrDefaultAsync(s => s.ProductId == productId && s.WarehouseId == warehouseId);
        stockLevel.Should().NotBeNull();
        stockLevel!.QuantityAvailable.Should().Be(25m);
        stockLevel.TenantId.Should().Be(tenantId);

        var persistedMovement = await db.Set<InventoryMovement>()
            .AsNoTracking()
            .SingleOrDefaultAsync(m => m.Id == movementId);
        persistedMovement.Should().NotBeNull();
        persistedMovement!.TenantId.Should().Be(tenantId);

        var outboxMessages = await db.OutboxMessages
            .AsNoTracking()
            .Where(o => o.TenantId == tenantId && o.Type.Contains(nameof(InventoryMovementRecordedIntegrationEventV1)))
            .ToListAsync();
        outboxMessages.Should().ContainSingle();
        var outboxMessage = outboxMessages.Single();
        outboxMessage.ProcessedOnUtc.Should().BeNull();

        var integrationEvent = JsonSerializer.Deserialize<InventoryMovementRecordedIntegrationEventV1>(
            outboxMessage.Content,
            s_jsonOptions);
        integrationEvent.Should().NotBeNull();
        integrationEvent!.MovementId.Should().Be(movementId);
        integrationEvent.ProductId.Should().Be(productId);
        integrationEvent.WarehouseId.Should().Be(warehouseId);
        integrationEvent.Quantity.Should().Be(25m);
        integrationEvent.MovementType.Should().Be("Adjustment");
        integrationEvent.TenantId.Should().Be(tenantId);

        _output.WriteLine(
            "[E2E] OK stock=25 movement=1 outbox=1 " +
            $"event={integrationEvent.MovementId}");
    }

    [Fact]
    public async Task ProductCatalogAndStock_CrossTenantIsolation_HidesForeignDataAndAllowsSameSkuPerTenant()
    {
        // Arrange: dos tenants reales con su propio almacén
        using var factory = new MsSqlWebApplicationFactory(_fixture.ConnectionString);
        var (clientA, userA, _) = await AuthenticatedClientFactory.CreateAuthenticatedClientAsync(
            factory,
            permissions: RequiredPermissions);
        var (clientB, userB, _) = await AuthenticatedClientFactory.CreateAuthenticatedClientAsync(
            factory,
            permissions: RequiredPermissions);

        Guid tenantA = userA.TenantId ?? throw new InvalidOperationException("Tenant A requerido.");
        Guid tenantB = userB.TenantId ?? throw new InvalidOperationException("Tenant B requerido.");
        tenantA.Should().NotBe(tenantB);

        Guid warehouseA = await SeedWarehouseAsync(factory, tenantA);
        Guid warehouseB = await SeedWarehouseAsync(factory, tenantB);
        _output.WriteLine($"[Isolation] tenantA={tenantA} tenantB={tenantB}");

        Guid categoryA = await CreateCategoryAsync(clientA, "A");
        Guid categoryB = await CreateCategoryAsync(clientB, "B");

        // Mismo SKU en ambos tenants: el índice único es (TenantId, Sku), no global.
        string sharedSku = $"SKU-{Guid.NewGuid():N}"[..20];
        Guid productA = await CreateProductAsync(clientA, categoryA, sharedSku, "Producto Tenant A");
        Guid productB = await CreateProductAsync(clientB, categoryB, sharedSku, "Producto Tenant B");

        await RecordStockAsync(clientA, productA, warehouseA, 10m);
        await RecordStockAsync(clientB, productB, warehouseB, 7m);

        // 1. Tenant A no puede leer el producto de Tenant B
        var foreignProduct = await clientA.GetAsync($"/api/v1/products/{productB}");
        foreignProduct.StatusCode.Should().Be(HttpStatusCode.NotFound);

        // 2. Tenant A no puede leer el stock del producto de Tenant B
        var foreignStock = await clientA.GetAsync($"/api/v1/inventory/products/{productB}/stock");
        foreignStock.StatusCode.Should().Be(HttpStatusCode.NotFound);

        // 3. Tenant A no puede registrar movimientos sobre el producto de Tenant B
        var foreignMovement = await clientA.PostAsJsonAsync("/api/v1/inventory/movements", new
        {
            productId = productB,
            warehouseId = warehouseB,
            quantity = 5m,
            movementType = "Adjustment",
            notes = "Intento cross-tenant"
        });
        foreignMovement.StatusCode.Should().Be(HttpStatusCode.NotFound);

        // 4. El listado de Tenant A solo devuelve su producto, pese al SKU compartido
        var listResponse = await clientA.GetAsync($"/api/v1/products?searchTerm={Uri.EscapeDataString(sharedSku)}&pageNumber=1&pageSize=100");
        string listBody = await listResponse.Content.ReadAsStringAsync();
        listResponse.StatusCode.Should().Be(HttpStatusCode.OK, because: listBody);
        using (var listDoc = JsonDocument.Parse(listBody))
        {
            listDoc.RootElement.GetProperty("totalCount").GetInt32().Should().Be(1);
            listDoc.RootElement.GetProperty("items")[0].GetProperty("id").GetGuid().Should().Be(productA);
        }

        // 5. El stock de cada tenant permanece intacto (el intento cross-tenant no alteró nada)
        (await GetStockAsync(clientA, productA)).Should().Be(10m);
        (await GetStockAsync(clientB, productB)).Should().Be(7m);

        _output.WriteLine("[Isolation] OK foreignRead=404 foreignStock=404 foreignMovement=404 stockA=10 stockB=7");
    }

    private static async Task<Guid> SeedWarehouseAsync(MsSqlWebApplicationFactory factory, Guid tenantId)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantSetter>().SetSuperAdmin(true);
        var db = scope.ServiceProvider.GetRequiredService<PosDbContext>();

        var address = Address.Create("Av. Integración 100", "Lima", "15001", "PE");
        var branch = Branch.Create(tenantId, $"Sucursal_{Guid.NewGuid():N}"[..20], address, "+51123456789", TimeProvider.System);
        db.Branches.Add(branch);

        var warehouse = Warehouse.Create(
            tenantId,
            branch.Id,
            $"Almacén_{Guid.NewGuid():N}"[..20],
            isDefault: true,
            timeProvider: TimeProvider.System);
        db.Warehouses.Add(warehouse);

        await db.SaveChangesAsync();
        return warehouse.Id;
    }

    private static async Task<Guid> CreateCategoryAsync(HttpClient client, string suffix)
    {
        var response = await client.PostAsJsonAsync("/api/v1/categories", new
        {
            name = $"Cat_{suffix}_{Guid.NewGuid():N}"[..30],
            description = $"Categoría de aislamiento {suffix}"
        });
        string body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.Created, because: body);
        return ReadId(body);
    }

    private static async Task<Guid> CreateProductAsync(HttpClient client, Guid categoryId, string sku, string name)
    {
        var response = await client.PostAsJsonAsync("/api/v1/products", new
        {
            name,
            sku,
            priceAmount = 9.99m,
            currency = "USD",
            categoryId
        });
        string body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.Created, because: body);
        return ReadId(body);
    }

    private static async Task RecordStockAsync(HttpClient client, Guid productId, Guid warehouseId, decimal quantity)
    {
        var response = await client.PostAsJsonAsync("/api/v1/inventory/movements", new
        {
            productId,
            warehouseId,
            quantity,
            movementType = "Adjustment",
            notes = "Stock inicial de aislamiento"
        });
        string body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.Created, because: body);
    }

    private static async Task<decimal> GetStockAsync(HttpClient client, Guid productId)
    {
        var response = await client.GetAsync($"/api/v1/inventory/products/{productId}/stock");
        string body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, because: body);
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.GetProperty("currentStockCalculated").GetDecimal();
    }

    private static Guid ReadId(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("id").GetGuid();
    }
}
