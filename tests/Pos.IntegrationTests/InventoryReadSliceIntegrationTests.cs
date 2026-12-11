using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pos.Application.Common.Authorization;
using Pos.Domain.Entities;
using Pos.Infrastructure.Multitenancy;
using Pos.Infrastructure.Persistence.Context;
using Pos.IntegrationTests.Fixtures;
using Xunit;

namespace Pos.IntegrationTests;

/// <summary>
/// Pruebas HTTP reales contra SQL Server para SLICE I-1: consultas de stock/Kardex,
/// umbrales mínimos y aislamiento entre tenants.
/// </summary>
[Collection("IntegrationTests")]
public class InventoryReadSliceIntegrationTests
{
    private static readonly string[] RequiredPermissions =
    [
        Permissions.Categories.Create,
        Permissions.Products.Create,
        Permissions.Products.View,
        Permissions.Inventory.View,
        Permissions.Inventory.AdjustStock,
        Permissions.Branches.Create,
        Permissions.Warehouses.Create
    ];

    private static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly MsSqlTestFixture _fixture;

    public InventoryReadSliceIntegrationTests(MsSqlTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task InventoryRead_FiltersThresholdsKardexAndStablePagination_AgainstSqlServer()
    {
        using var factory = new MsSqlWebApplicationFactory(_fixture.ConnectionString);
        var (client, user, _) = await AuthenticatedClientFactory.CreateAuthenticatedClientAsync(
            factory,
            permissions: RequiredPermissions);
        Guid tenantId = user.TenantId ?? throw new InvalidOperationException("Tenant requerido.");

        string suffix = Guid.NewGuid().ToString("N")[..12];
        string prefix = $"I1-{suffix}";
        Guid categoryId = await CreateCategoryAsync(client, $"Categoría {prefix}");
        Guid branchId = await CreateBranchAsync(client, $"Sucursal {prefix}");
        Guid warehouseA = await CreateWarehouseAsync(client, branchId, $"Almacén A {prefix}", true);
        Guid warehouseB = await CreateWarehouseAsync(client, branchId, $"Almacén B {prefix}", false);

        string mainSku = $"SKU-{suffix}-MAIN";
        string mainBarcode = $"BC-{suffix}-MAIN";
        Guid mainProduct = await CreateProductAsync(
            client, categoryId, $"{prefix} Principal", mainSku, mainBarcode);
        Guid nameProduct = await CreateProductAsync(
            client, categoryId, $"{prefix} Nombre Único", $"SKU-{suffix}-NAME", $"BC-{suffix}-NAME");
        string searchableSku = $"SKU-{suffix}-FIND";
        Guid skuProduct = await CreateProductAsync(
            client, categoryId, $"{prefix} Buscar SKU", searchableSku, $"BC-{suffix}-SKU");
        string searchableBarcode = $"BC-{suffix}-FIND";
        Guid barcodeProduct = await CreateProductAsync(
            client, categoryId, $"{prefix} Buscar Barcode", $"SKU-{suffix}-BAR", searchableBarcode);

        Guid percentLiteral = await CreateProductAsync(
            client, categoryId, $"{prefix} Cien% Cobre", $"SKU-{suffix}-PCTL", $"BC-{suffix}-PCTL");
        await CreateProductAsync(
            client, categoryId, $"{prefix} CienX Cobre", $"SKU-{suffix}-PCTX", $"BC-{suffix}-PCTX");
        Guid underscoreLiteral = await CreateProductAsync(
            client, categoryId, $"{prefix} Guion_Jo", $"SKU-{suffix}-UNDL", $"BC-{suffix}-UNDL");
        await CreateProductAsync(
            client, categoryId, $"{prefix} GuionXJo", $"SKU-{suffix}-UNDX", $"BC-{suffix}-UNDX");
        Guid paginationProduct = await CreateProductAsync(
            client, categoryId, $"{prefix} Paginación", $"SKU-{suffix}-PAGE", $"BC-{suffix}-PAGE");

        Guid mainAdjustment = await RecordMovementAsync(
            client, mainProduct, warehouseA, 10m, "Adjustment", $"{prefix} ajuste principal");
        Guid mainReturn = await RecordMovementAsync(
            client, mainProduct, warehouseA, 2m, "ReturnFromCustomer", $"{prefix} devolución");
        Guid mainOtherWarehouse = await RecordMovementAsync(
            client, mainProduct, warehouseB, 3m, "Adjustment", $"{prefix} otro almacén");

        foreach (Guid productId in new[]
                 {
                     nameProduct, skuProduct, barcodeProduct, percentLiteral,
                     // Los productos comodín también necesitan stock para aparecer en el listado.
                 })
        {
            await RecordMovementAsync(client, productId, warehouseA, 4m, "Adjustment", prefix);
        }

        Guid percentWildcard = await FindProductIdBySkuAsync(client, $"SKU-{suffix}-PCTX");
        Guid underscoreWildcard = await FindProductIdBySkuAsync(client, $"SKU-{suffix}-UNDX");
        await RecordMovementAsync(client, percentWildcard, warehouseA, 4m, "Adjustment", prefix);
        await RecordMovementAsync(client, underscoreWildcard, warehouseA, 4m, "Adjustment", prefix);
        await RecordMovementAsync(client, underscoreLiteral, warehouseA, 4m, "Adjustment", prefix);

        var paginationIds = new List<Guid>();
        for (int i = 0; i < 5; i++)
        {
            paginationIds.Add(await RecordMovementAsync(
                client, paginationProduct, warehouseA, 1m, "Adjustment", $"{prefix} página {i}"));
        }

        DateTime mainFromUtc = new(2026, 4, 10, 10, 0, 0, DateTimeKind.Utc);
        DateTime mainToUtc = mainFromUtc.AddHours(2);
        await SetOccurredAtUtcAsync(factory, tenantId, new Dictionary<Guid, DateTime>
        {
            [mainAdjustment] = mainFromUtc,
            [mainReturn] = mainFromUtc.AddHours(1),
            [mainOtherWarehouse] = mainToUtc
        });
        DateTime paginationDateUtc = new(2026, 4, 11, 10, 0, 0, DateTimeKind.Utc);
        await SetOccurredAtUtcAsync(
            factory,
            tenantId,
            paginationIds.ToDictionary(id => id, _ => paginationDateUtc));

        // WarehouseId limita el stock y los DTO incluyen producto, almacén y umbrales.
        var warehouseAStock = await ReadStockAsync(
            client, $"warehouseId={warehouseA}&searchTerm={Escape(prefix)}&pageNumber=1&pageSize=100");
        Assert.Equal(9, warehouseAStock.TotalCount);
        Assert.All(warehouseAStock.Items, item => Assert.Equal(warehouseA, item.WarehouseId));

        var warehouseBStock = await ReadStockAsync(
            client, $"warehouseId={warehouseB}&searchTerm={Escape(prefix)}&pageNumber=1&pageSize=100");
        StockItem otherWarehouseItem = Assert.Single(warehouseBStock.Items);
        Assert.Equal(1, warehouseBStock.TotalCount);
        Assert.Equal(mainProduct, otherWarehouseItem.ProductId);
        Assert.Equal($"{prefix} Principal", otherWarehouseItem.ProductName);
        Assert.Equal(mainSku.ToUpperInvariant(), otherWarehouseItem.Sku);
        Assert.Equal(mainBarcode, otherWarehouseItem.Barcode);
        Assert.Equal(warehouseB, otherWarehouseItem.WarehouseId);
        Assert.Equal($"Almacén B {prefix}", otherWarehouseItem.WarehouseName);
        Assert.Equal(3m, otherWarehouseItem.QuantityAvailable);
        Assert.Equal(3m, otherWarehouseItem.TotalPhysical);
        Assert.Equal(0m, otherWarehouseItem.MinStockThreshold);
        Assert.False(otherWarehouseItem.IsBelowMinThreshold);

        // Búsqueda por nombre, SKU y barcode; % y _ son caracteres literales.
        StockItem byName = Assert.Single((await ReadStockAsync(
            client, $"warehouseId={warehouseA}&searchTerm={Escape($"{prefix} Nombre Único")}&pageSize=100")).Items);
        Assert.Equal(nameProduct, byName.ProductId);
        StockItem bySku = Assert.Single((await ReadStockAsync(
            client, $"searchTerm={Escape(searchableSku)}&pageSize=100")).Items);
        Assert.Equal(skuProduct, bySku.ProductId);
        StockItem byBarcode = Assert.Single((await ReadStockAsync(
            client, $"searchTerm={Escape(searchableBarcode)}&pageSize=100")).Items);
        Assert.Equal(barcodeProduct, byBarcode.ProductId);

        var percentSearch = await ReadStockAsync(
            client, $"searchTerm={Escape($"{prefix} Cien%")}&pageSize=100");
        Assert.Equal(1, percentSearch.TotalCount);
        Assert.Equal(percentLiteral, Assert.Single(percentSearch.Items).ProductId);
        var underscoreSearch = await ReadStockAsync(
            client, $"searchTerm={Escape($"{prefix} Guion_Jo")}&pageSize=100");
        Assert.Equal(1, underscoreSearch.TotalCount);
        Assert.Equal(underscoreLiteral, Assert.Single(underscoreSearch.Items).ProductId);

        // CASO: Búsqueda exacta por código de barras
        // Se compara el valor convertido del barcode contra el término de búsqueda exacto.
        string exactBarcode = $"BC-{suffix}-EXACT";
        Guid exactBarcodeProduct = await CreateProductAsync(
            client, categoryId, $"{prefix} Barcode Exact", $"SKU-{suffix}-EXACT", exactBarcode);
        await RecordMovementAsync(client, exactBarcodeProduct, warehouseA, 1m, "Adjustment", prefix);
        var exactBarcodeSearch = await ReadStockAsync(
            client, $"searchTerm={Escape(exactBarcode)}&pageSize=100");
        Assert.Equal(1, exactBarcodeSearch.TotalCount);
        Assert.Equal(exactBarcodeProduct, Assert.Single(exactBarcodeSearch.Items).ProductId);

        // CASO: Búsqueda parcial por nombre (subcadena contenida en el nombre)
        string partialName = "Nombre Parcial";
        Guid partialNameProduct = await CreateProductAsync(
            client, categoryId, $"{prefix} {partialName}", $"SKU-{suffix}-PART", $"BC-{suffix}-PART");
        await RecordMovementAsync(client, partialNameProduct, warehouseA, 1m, "Adjustment", prefix);
        var partialNameSearch = await ReadStockAsync(
            client, $"searchTerm={Escape(partialName)}&pageSize=100");
        Assert.True(partialNameSearch.TotalCount > 0,
            $"Expected partial name search to return results, got TotalCount={partialNameSearch.TotalCount}");
        var partialItem = partialNameSearch.Items.First(p => p.ProductId == partialNameProduct);
        Assert.Equal(partialNameProduct, partialItem.ProductId);

        // LowStockOnly cambia con PATCH del umbral: aparece al subirlo y desaparece al bajarlo.
        StockItem mainWarehouseItem = Assert.Single((await ReadStockAsync(
            client, $"warehouseId={warehouseA}&searchTerm={Escape(mainSku)}&pageSize=100")).Items);
        var lowBefore = await ReadStockAsync(
            client, $"warehouseId={warehouseA}&searchTerm={Escape(prefix)}&lowStockOnly=true&pageSize=100");
        Assert.Equal(0, lowBefore.TotalCount);

        await UpdateThresholdAsync(client, mainWarehouseItem.Id, 20m, HttpStatusCode.NoContent);
        var lowAfterRaise = await ReadStockAsync(
            client, $"warehouseId={warehouseA}&searchTerm={Escape(prefix)}&lowStockOnly=true&pageSize=100");
        Assert.Equal(1, lowAfterRaise.TotalCount);
        StockItem lowItem = Assert.Single(lowAfterRaise.Items);
        Assert.Equal(mainWarehouseItem.Id, lowItem.Id);
        Assert.Equal(20m, lowItem.MinStockThreshold);
        Assert.True(lowItem.IsBelowMinThreshold);

        await UpdateThresholdAsync(client, mainWarehouseItem.Id, 5m, HttpStatusCode.NoContent);
        var lowAfterLower = await ReadStockAsync(
            client, $"warehouseId={warehouseA}&searchTerm={Escape(prefix)}&lowStockOnly=true&pageSize=100");
        Assert.Equal(0, lowAfterLower.TotalCount);
        StockItem normalItem = Assert.Single((await ReadStockAsync(
            client, $"warehouseId={warehouseA}&searchTerm={Escape(mainSku)}&pageSize=100")).Items);
        Assert.Equal(5m, normalItem.MinStockThreshold);
        Assert.False(normalItem.IsBelowMinThreshold);

        // Kardex por tipo, producto/almacén y rango UTC [createdFrom, createdTo).
        var allMainMovements = await ReadMovementsAsync(client, $"productId={mainProduct}&pageSize=100");
        Assert.Equal(3, allMainMovements.TotalCount);
        var expectedMainOrder = await ReadMovementOrderAsync(factory, tenantId, mainProduct);
        Assert.Equal(expectedMainOrder, allMainMovements.Items.Select(item => item.Id).ToList());
        Assert.All(allMainMovements.Items, item =>
        {
            Assert.Equal(mainProduct, item.ProductId);
            Assert.Equal($"{prefix} Principal", item.ProductName);
            Assert.Equal(mainSku.ToUpperInvariant(), item.Sku);
        });

        var adjustments = await ReadMovementsAsync(
            client, $"productId={mainProduct}&movementType=Adjustment&pageSize=100");
        Assert.Equal(2, adjustments.TotalCount);
        Assert.All(adjustments.Items, item => Assert.Equal("Adjustment", item.MovementTypeName));
        var adjustmentsInA = await ReadMovementsAsync(
            client, $"productId={mainProduct}&warehouseId={warehouseA}&movementType=Adjustment&pageSize=100");
        Assert.Equal(mainAdjustment, Assert.Single(adjustmentsInA.Items).Id);
        var returns = await ReadMovementsAsync(
            client, $"productId={mainProduct}&movementType=ReturnFromCustomer&pageSize=100");
        Assert.Equal(mainReturn, Assert.Single(returns.Items).Id);

        var range = await ReadMovementsAsync(
            client,
            $"productId={mainProduct}&createdFrom={Escape(FormatUtc(mainFromUtc))}" +
            $"&createdTo={Escape(FormatUtc(mainToUtc))}&pageSize=100");
        Assert.Equal(2, range.TotalCount);
        Assert.Equal(new[] { mainReturn, mainAdjustment }, range.Items.Select(item => item.Id).ToArray());
        Assert.DoesNotContain(range.Items, item => item.Id == mainOtherWarehouse);
        Assert.Contains(range.Items, item => item.Id == mainAdjustment && item.OccurredAtUtc == mainFromUtc);

        // Misma fecha: el desempate por Id evita repeticiones/omisiones entre páginas.
        var pageOne = await ReadMovementsAsync(
            client, $"productId={paginationProduct}&pageNumber=1&pageSize=2");
        var pageTwo = await ReadMovementsAsync(
            client, $"productId={paginationProduct}&pageNumber=2&pageSize=2");
        var pageThree = await ReadMovementsAsync(
            client, $"productId={paginationProduct}&pageNumber=3&pageSize=2");
        Assert.Equal(5, pageOne.TotalCount);
        var pagedIds = pageOne.Items.Select(item => item.Id)
            .Concat(pageTwo.Items.Select(item => item.Id))
            .Concat(pageThree.Items.Select(item => item.Id))
            .ToList();
        Assert.Equal(5, pagedIds.Count);
        Assert.Equal(5, pagedIds.Distinct().Count());
        Assert.Equal(paginationIds.OrderBy(id => id), pagedIds.OrderBy(id => id));
        var expectedPaginationOrder = await ReadMovementOrderAsync(factory, tenantId, paginationProduct);
        Assert.Equal(expectedPaginationOrder, pagedIds);
        Assert.All(pageOne.Items.Concat(pageTwo.Items).Concat(pageThree.Items),
            item => Assert.Equal(paginationDateUtc, item.OccurredAtUtc));

        // Contratos de validación y ProductDto sin stockQuantity.
        await AssertProblemCodeAsync(
            client, "/api/v1/inventory/stock?pageSize=0", "Inventory.PageSizeOutOfRange");
        await AssertProblemCodeAsync(
            client, "/api/v1/inventory/movements?pageSize=101", "Inventory.PageSizeOutOfRange");
        await AssertProblemCodeAsync(
            client,
            $"/api/v1/inventory/movements?createdFrom={Escape(FormatUtc(mainToUtc))}" +
            $"&createdTo={Escape(FormatUtc(mainFromUtc))}",
            "Inventory.InvalidDateRange");

        var productResponse = await client.GetAsync($"/api/v1/products/{mainProduct}");
        string productBody = await productResponse.Content.ReadAsStringAsync();
        Assert.True(productResponse.StatusCode == HttpStatusCode.OK, productBody);
        using var productDocument = JsonDocument.Parse(productBody);
        Assert.DoesNotContain(productDocument.RootElement.EnumerateObject(), property =>
            string.Equals(property.Name, "stockQuantity", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task InventoryReadAndThreshold_CrossTenantIsolation_ReturnsEmptyAnd404WithoutChanges()
    {
        using var factory = new MsSqlWebApplicationFactory(_fixture.ConnectionString);
        var (clientA, userA, _) = await AuthenticatedClientFactory.CreateAuthenticatedClientAsync(
            factory,
            permissions: RequiredPermissions);
        var (clientB, userB, _) = await AuthenticatedClientFactory.CreateAuthenticatedClientAsync(
            factory,
            permissions: RequiredPermissions);

        Guid tenantA = userA.TenantId ?? throw new InvalidOperationException("Tenant A requerido.");
        Guid tenantB = userB.TenantId ?? throw new InvalidOperationException("Tenant B requerido.");
        Assert.NotEqual(tenantA, tenantB);

        string suffix = Guid.NewGuid().ToString("N")[..12];
        string prefix = $"I1X-{suffix}";
        Guid categoryId = await CreateCategoryAsync(clientA, $"Categoría {prefix}");
        Guid branchId = await CreateBranchAsync(clientA, $"Sucursal {prefix}");
        Guid warehouseA = await CreateWarehouseAsync(clientA, branchId, $"Almacén {prefix}", true);
        string sku = $"SKU-{suffix}-ISO";
        Guid productA = await CreateProductAsync(
            clientA, categoryId, $"{prefix} Producto A", sku, $"BC-{suffix}-ISO");
        await RecordMovementAsync(clientA, productA, warehouseA, 11m, "Adjustment", prefix);

        StockItem stockA = Assert.Single((await ReadStockAsync(
            clientA, $"searchTerm={Escape(prefix)}&pageSize=100")).Items);
        await UpdateThresholdAsync(clientA, stockA.Id, 7m, HttpStatusCode.NoContent);

        // Tenant B no recibe filas de A ni filtrando por los identificadores ajenos.
        var stockB = await ReadStockAsync(clientB, $"searchTerm={Escape(prefix)}&pageSize=100");
        Assert.Equal(0, stockB.TotalCount);
        Assert.Empty(stockB.Items);
        var allStockB = await ReadStockAsync(clientB, "pageSize=100");
        Assert.Equal(0, allStockB.TotalCount);

        var movementsB = await ReadMovementsAsync(
            clientB, $"productId={productA}&warehouseId={warehouseA}&pageSize=100");
        Assert.Equal(0, movementsB.TotalCount);
        Assert.Empty(movementsB.Items);
        var allMovementsB = await ReadMovementsAsync(clientB, "pageSize=100");
        Assert.Equal(0, allMovementsB.TotalCount);

        // El 404 no filtra existencia ni permite cambiar el umbral del tenant A.
        await UpdateThresholdAsync(clientB, stockA.Id, 99m, HttpStatusCode.NotFound);
        StockItem unchangedA = Assert.Single((await ReadStockAsync(
            clientA, $"searchTerm={Escape(sku)}&pageSize=100")).Items);
        Assert.Equal(7m, unchangedA.MinStockThreshold);
        Assert.Equal(11m, unchangedA.QuantityAvailable);

        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantSetter>().SetSuperAdmin(true);
        var db = scope.ServiceProvider.GetRequiredService<PosDbContext>();
        StockLevel persistedA = await db.StockLevels
            .IgnoreQueryFilters()
            .AsNoTracking()
            .SingleAsync(stock => stock.Id == stockA.Id);
        Assert.Equal(tenantA, persistedA.TenantId);
        Assert.Equal(7m, persistedA.MinStockThreshold);
        Assert.Equal(11m, persistedA.QuantityAvailable);
    }

    private sealed record Page<T>(IReadOnlyList<T> Items, int TotalCount);

    private sealed record StockItem(
        Guid Id,
        Guid ProductId,
        string ProductName,
        string Sku,
        string? Barcode,
        Guid WarehouseId,
        string WarehouseName,
        Guid? ContainerId,
        decimal QuantityAvailable,
        decimal QuantityReserved,
        decimal TotalPhysical,
        decimal MinStockThreshold,
        bool IsBelowMinThreshold);

    private sealed record MovementItem(
        Guid Id,
        Guid ProductId,
        string ProductName,
        string Sku,
        string? Barcode,
        Guid WarehouseId,
        string WarehouseName,
        decimal Quantity,
        string MovementTypeName,
        Guid? ReferenceId,
        string? Notes,
        DateTime OccurredAtUtc,
        DateTime CreatedAtUtc);

    private static string Escape(string value) => Uri.EscapeDataString(value);

    private static string FormatUtc(DateTime value) =>
        value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static async Task<Page<StockItem>> ReadStockAsync(HttpClient client, string query)
    {
        return await ReadPageAsync<StockItem>(client, $"/api/v1/inventory/stock?{query}");
    }

    private static async Task<Page<MovementItem>> ReadMovementsAsync(HttpClient client, string query)
    {
        return await ReadPageAsync<MovementItem>(client, $"/api/v1/inventory/movements?{query}");
    }

    private static async Task<Page<T>> ReadPageAsync<T>(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET {url}: {body}");
        var page = JsonSerializer.Deserialize<Page<T>>(body, s_jsonOptions);
        Assert.NotNull(page);
        return page!;
    }

    private static async Task<Guid> CreateCategoryAsync(HttpClient client, string name)
    {
        var response = await client.PostAsJsonAsync("/api/v1/categories", new
        {
            name,
            description = "Datos de SLICE I-1"
        });
        return await ReadCreatedIdAsync(response, "categoría");
    }

    private static async Task<Guid> CreateBranchAsync(HttpClient client, string name)
    {
        var response = await client.PostAsJsonAsync("/api/v1/branches", new
        {
            name,
            street = "Av. Integración 100",
            city = "Lima",
            country = "PE",
            zipCode = "15001",
            phoneNumber = "+51123456789"
        });
        return await ReadCreatedIdAsync(response, "sucursal");
    }

    private static async Task<Guid> CreateWarehouseAsync(
        HttpClient client,
        Guid branchId,
        string name,
        bool isDefault)
    {
        var response = await client.PostAsJsonAsync("/api/v1/warehouses", new
        {
            branchId,
            name,
            isDefault,
            description = "Almacén de SLICE I-1"
        });
        return await ReadCreatedIdAsync(response, "almacén");
    }

    private static async Task<Guid> CreateProductAsync(
        HttpClient client,
        Guid categoryId,
        string name,
        string sku,
        string barcode)
    {
        var response = await client.PostAsJsonAsync("/api/v1/products", new
        {
            name,
            sku,
            priceAmount = 12.50m,
            currency = "USD",
            categoryId,
            description = "Producto de SLICE I-1",
            barcode
        });
        return await ReadCreatedIdAsync(response, "producto");
    }

    private static async Task<Guid> RecordMovementAsync(
        HttpClient client,
        Guid productId,
        Guid warehouseId,
        decimal quantity,
        string movementType,
        string notes)
    {
        var response = await client.PostAsJsonAsync("/api/v1/inventory/movements", new
        {
            productId,
            warehouseId,
            quantity,
            movementType,
            notes
        });
        return await ReadCreatedIdAsync(response, "movimiento");
    }

    private static async Task<Guid> ReadCreatedIdAsync(HttpResponseMessage response, string resource)
    {
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(
            response.StatusCode == HttpStatusCode.Created,
            $"No se pudo crear {resource}: {(int)response.StatusCode} {body}");
        using var document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty("id").GetGuid();
    }

    private static async Task<Guid> FindProductIdBySkuAsync(HttpClient client, string sku)
    {
        var response = await client.GetAsync($"/api/v1/products?searchTerm={Escape(sku)}&pageSize=100");
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        using var document = JsonDocument.Parse(body);
        JsonElement product = Assert.Single(document.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal(sku.ToUpperInvariant(), product.GetProperty("sku").GetString());
        return product.GetProperty("id").GetGuid();
    }

    private static async Task UpdateThresholdAsync(
        HttpClient client,
        Guid stockLevelId,
        decimal threshold,
        HttpStatusCode expectedStatus)
    {
        var response = await client.PatchAsJsonAsync(
            $"/api/v1/inventory/stock/{stockLevelId}/min-threshold",
            new { minStockThreshold = threshold });
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(
            response.StatusCode == expectedStatus,
            $"PATCH umbral {stockLevelId}: {(int)response.StatusCode} {body}");
    }

    private static async Task AssertProblemCodeAsync(HttpClient client, string url, string expectedCode)
    {
        var response = await client.GetAsync(url);
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"GET {url}: {body}");
        using var document = JsonDocument.Parse(body);
        Assert.True(document.RootElement.TryGetProperty("code", out var code), body);
        Assert.Equal(expectedCode, code.GetString());
    }

    private static async Task SetOccurredAtUtcAsync(
        MsSqlWebApplicationFactory factory,
        Guid tenantId,
        IReadOnlyDictionary<Guid, DateTime> movementDates)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantSetter>().SetTenantId(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<PosDbContext>();
        foreach ((Guid movementId, DateTime occurredAtUtc) in movementDates)
        {
            int updated = await db.Set<InventoryMovement>()
                .Where(movement => movement.Id == movementId)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(movement => movement.OccurredAtUtc, occurredAtUtc));
            Assert.True(updated == 1, $"Movimiento {movementId} actualizó {updated} filas.");
        }
    }

    private static async Task<IReadOnlyList<Guid>> ReadMovementOrderAsync(
        MsSqlWebApplicationFactory factory,
        Guid tenantId,
        Guid productId)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantSetter>().SetTenantId(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<PosDbContext>();
        return await db.Set<InventoryMovement>()
            .AsNoTracking()
            .Where(movement => movement.ProductId == productId)
            .OrderByDescending(movement => movement.OccurredAtUtc)
            .ThenBy(movement => movement.Id)
            .Select(movement => movement.Id)
            .ToListAsync();
    }
}
