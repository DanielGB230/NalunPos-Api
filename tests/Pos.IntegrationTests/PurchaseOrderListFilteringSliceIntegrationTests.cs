using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pos.Application.Common.Authorization;
using Pos.Domain.Entities;
using Pos.Domain.Enums;
using Pos.Domain.ValueObjects;
using Pos.IntegrationTests.Fixtures;
using Xunit;

namespace Pos.IntegrationTests;

/// <summary>
/// Pruebas de integración reales contra SQL Server para el listado y el resumen de Órdenes de Compra:
/// respuesta JSON real, nombres de proveedor y almacén sin N+1, filtros de servidor (búsqueda escapada,
/// estado y rango [from, to)), paginación estable con desempate por Id, códigos de error estables,
/// contadores reales por estado y aislamiento cross-tenant. Sin mocks.
/// </summary>
[Collection("IntegrationTests")]
public class PurchaseOrderListFilteringSliceIntegrationTests
{
    private readonly MsSqlTestFixture _fixture;

    public PurchaseOrderListFilteringSliceIntegrationTests(MsSqlTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task PurchaseOrderListAndSummary_FilterBySearchStatusDateRangeAndPaginate_AgainstSqlServer()
    {
        using var factory = new MsSqlWebApplicationFactory(_fixture.ConnectionString);
        var (client, user, _) = await AuthenticatedClientFactory.CreateAuthenticatedClientAsync(
            factory,
            permissions:
            [
                Permissions.PurchaseOrders.View,
                Permissions.PurchaseOrders.Send,
                Permissions.PurchaseOrders.Receive
            ]);

        using (client)
        {
            Guid tenantId = user.TenantId ?? throw new InvalidOperationException("El usuario de prueba debe pertenecer a un tenant.");
            string suffix = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
            string prefix = $"OC{suffix}";

            PurchaseOrderCatalogData catalog = await SeedCatalogAsync(_fixture, tenantId, prefix);

            var specs = new List<PurchaseOrderSpec>
            {
                new($"{prefix}-ORD-01", catalog.SupplierAlfaId, catalog.WarehouseAId, PurchaseOrderStatus.Draft),
                new($"{prefix}-ORD-02", catalog.SupplierBetaId, catalog.WarehouseBId, PurchaseOrderStatus.Sent),
                new($"{prefix}-ORD-03", catalog.SupplierAlfaId, catalog.WarehouseAId, PurchaseOrderStatus.PartiallyReceived),
                new($"{prefix}-ORD-04", catalog.SupplierBetaId, catalog.WarehouseBId, PurchaseOrderStatus.Received),
                new($"{prefix}-ORD-05", catalog.SupplierAlfaId, catalog.WarehouseAId, PurchaseOrderStatus.Cancelled),
                new($"{prefix}-ORD-06", catalog.SupplierPercentId, catalog.WarehouseAId, PurchaseOrderStatus.Draft),
                new($"{prefix}-ORD-07", catalog.SupplierPercentTrapId, catalog.WarehouseAId, PurchaseOrderStatus.Draft),
                new($"{prefix}-ORD-08", catalog.SupplierUnderscoreId, catalog.WarehouseAId, PurchaseOrderStatus.Draft),
                new($"{prefix}-ORD-09", catalog.SupplierUnderscoreTrapId, catalog.WarehouseAId, PurchaseOrderStatus.Draft),
                new($"{prefix}-PAG-01", catalog.SupplierAlfaId, catalog.WarehouseAId, PurchaseOrderStatus.Draft),
                new($"{prefix}-PAG-02", catalog.SupplierAlfaId, catalog.WarehouseAId, PurchaseOrderStatus.Draft),
                new($"{prefix}-PAG-03", catalog.SupplierAlfaId, catalog.WarehouseAId, PurchaseOrderStatus.Draft),
                new($"{prefix}-PAG-04", catalog.SupplierAlfaId, catalog.WarehouseAId, PurchaseOrderStatus.Draft),
                new($"{prefix}-PAG-05", catalog.SupplierAlfaId, catalog.WarehouseAId, PurchaseOrderStatus.Draft),
                new($"{prefix}-BORDE-INICIO", catalog.SupplierAlfaId, catalog.WarehouseAId, PurchaseOrderStatus.Draft),
                new($"{prefix}-BORDE-MEDIO", catalog.SupplierAlfaId, catalog.WarehouseAId, PurchaseOrderStatus.Draft),
                new($"{prefix}-BORDE-FIN", catalog.SupplierAlfaId, catalog.WarehouseAId, PurchaseOrderStatus.Draft),
                new($"{prefix}-BORDE-FUERA", catalog.SupplierAlfaId, catalog.WarehouseAId, PurchaseOrderStatus.Draft)
            };

            IReadOnlyList<SeededPurchaseOrder> seeded = await SeedPurchaseOrdersAsync(
                _fixture,
                tenantId,
                catalog.ProductId,
                specs);

            Guid order01Id = seeded[0].Id;
            Guid order02Id = seeded[1].Id;
            Guid order03Id = seeded[2].Id;
            Guid order04Id = seeded[3].Id;
            Guid order05Id = seeded[4].Id;
            Guid order06Id = seeded[5].Id;
            Guid order07Id = seeded[6].Id;
            Guid order08Id = seeded[7].Id;
            Guid order09Id = seeded[8].Id;
            Guid[] paginationIds = seeded.Skip(9).Take(5).Select(o => o.Id).ToArray();
            Guid atLowerBoundId = seeded[14].Id;
            Guid insideBoundId = seeded[15].Id;
            Guid atUpperBoundId = seeded[16].Id;
            Guid afterUpperBoundId = seeded[17].Id;

            DateTime from = new(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc);
            DateTime to = new(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);
            DateTime middle = new(2026, 2, 15, 12, 0, 0, DateTimeKind.Utc);

            foreach (Guid id in paginationIds)
            {
                await SetPurchaseOrderCreatedAtUtcAsync(tenantId, id, middle);
            }

            await SetPurchaseOrderCreatedAtUtcAsync(tenantId, atLowerBoundId, from);
            await SetPurchaseOrderCreatedAtUtcAsync(tenantId, insideBoundId, middle);
            await SetPurchaseOrderCreatedAtUtcAsync(tenantId, atUpperBoundId, to);
            await SetPurchaseOrderCreatedAtUtcAsync(tenantId, afterUpperBoundId, to.AddDays(1));

            string searchPrefix = Uri.EscapeDataString(prefix);

            // --- Respuesta JSON real: items + totalCount, más de una página acotada por pageSize.
            PurchaseOrderListPage firstPage = await ReadListAsync(
                client,
                $"/api/v1/purchase-orders?pageNumber=1&pageSize=5&searchTerm={searchPrefix}");
            Assert.Equal(18, firstPage.TotalCount);
            Assert.Equal(5, firstPage.Items.Count);
            Assert.True(firstPage.TotalCount > firstPage.Items.Count);

            // --- La búsqueda por número de orden devuelve el nombre real de proveedor y almacén.
            PurchaseOrderListPage byOrderNumber = await ReadListAsync(
                client,
                $"/api/v1/purchase-orders?pageNumber=1&pageSize=100" +
                $"&searchTerm={Uri.EscapeDataString($"{prefix}-ORD-01")}");
            PurchaseOrderListItem onlyOrder01 = Assert.Single(byOrderNumber.Items);
            Assert.Equal(1, byOrderNumber.TotalCount);
            Assert.Equal(order01Id, onlyOrder01.Id);
            Assert.Equal($"{prefix}-ORD-01", onlyOrder01.OrderNumber);
            Assert.Equal($"{prefix} Proveedor Alfa", onlyOrder01.SupplierName);
            Assert.Equal($"{prefix} Almacén A", onlyOrder01.WarehouseName);
            Assert.Equal("Draft", onlyOrder01.Status);

            // --- La búsqueda también cubre el nombre del proveedor.
            PurchaseOrderListPage bySupplier = await ReadListAsync(
                client,
                $"/api/v1/purchase-orders?pageNumber=1&pageSize=100" +
                $"&searchTerm={Uri.EscapeDataString($"{prefix} Proveedor Beta")}");
            Assert.Equal(2, bySupplier.TotalCount);
            Assert.Equal(2, bySupplier.Items.Count);
            Assert.Contains(bySupplier.Items, item => item.Id == order02Id && item.Status == "Sent");
            Assert.Contains(bySupplier.Items, item => item.Id == order04Id && item.Status == "Received");
            Assert.All(bySupplier.Items, item => Assert.Equal($"{prefix} Proveedor Beta", item.SupplierName));
            Assert.All(bySupplier.Items, item => Assert.Equal($"{prefix} Almacén B", item.WarehouseName));

            // --- Filtro por estado: solo ese estado y totalCount correcto.
            PurchaseOrderListPage draftFilter = await ReadListAsync(
                client,
                $"/api/v1/purchase-orders?pageNumber=1&pageSize=100" +
                $"&searchTerm={searchPrefix}&status=Draft");
            Assert.Equal(14, draftFilter.TotalCount);
            Assert.Equal(14, draftFilter.Items.Count);
            Assert.All(draftFilter.Items, item => Assert.Equal("Draft", item.Status));

            PurchaseOrderListPage cancelledFilter = await ReadListAsync(
                client,
                $"/api/v1/purchase-orders?pageNumber=1&pageSize=100" +
                $"&searchTerm={searchPrefix}&status=Cancelled");
            Assert.Equal(1, cancelledFilter.TotalCount);
            PurchaseOrderListItem onlyCancelled = Assert.Single(cancelledFilter.Items);
            Assert.Equal(order05Id, onlyCancelled.Id);
            Assert.Equal("Cancelled", onlyCancelled.Status);

            // --- Filtros existentes por proveedor y almacén siguen operando en servidor.
            PurchaseOrderListPage supplierFilter = await ReadListAsync(
                client,
                $"/api/v1/purchase-orders?pageNumber=1&pageSize=100" +
                $"&searchTerm={searchPrefix}&supplierId={catalog.SupplierBetaId}");
            Assert.Equal(2, supplierFilter.TotalCount);
            Assert.Equal(2, supplierFilter.Items.Count);
            Assert.All(supplierFilter.Items, item => Assert.Equal($"{prefix} Proveedor Beta", item.SupplierName));

            PurchaseOrderListPage warehouseFilter = await ReadListAsync(
                client,
                $"/api/v1/purchase-orders?pageNumber=1&pageSize=100" +
                $"&searchTerm={searchPrefix}&warehouseId={catalog.WarehouseBId}");
            Assert.Equal(2, warehouseFilter.TotalCount);
            Assert.Equal(2, warehouseFilter.Items.Count);
            Assert.All(warehouseFilter.Items, item => Assert.Equal($"{prefix} Almacén B", item.WarehouseName));

            // --- % y _ se buscan literalmente (si no, devolverían 2 coincidencias cada uno).
            PurchaseOrderListPage percentSearch = await ReadListAsync(
                client,
                $"/api/v1/purchase-orders?pageNumber=1&pageSize=100" +
                $"&searchTerm={Uri.EscapeDataString($"{prefix} Cien%")}");
            Assert.Equal(1, percentSearch.TotalCount);
            PurchaseOrderListItem onlyPercent = Assert.Single(percentSearch.Items);
            Assert.Equal(order06Id, onlyPercent.Id);
            Assert.DoesNotContain(percentSearch.Items, item => item.Id == order07Id);

            PurchaseOrderListPage underscoreSearch = await ReadListAsync(
                client,
                $"/api/v1/purchase-orders?pageNumber=1&pageSize=100" +
                $"&searchTerm={Uri.EscapeDataString($"{prefix} Guion_Jo")}");
            Assert.Equal(1, underscoreSearch.TotalCount);
            PurchaseOrderListItem onlyUnderscore = Assert.Single(underscoreSearch.Items);
            Assert.Equal(order08Id, onlyUnderscore.Id);
            Assert.DoesNotContain(underscoreSearch.Items, item => item.Id == order09Id);

            // --- Rango [from, to): inicio inclusivo, límite superior EXCLUSIVO.
            PurchaseOrderListPage rangeFilter = await ReadListAsync(
                client,
                $"/api/v1/purchase-orders?pageNumber=1&pageSize=100" +
                $"&searchTerm={searchPrefix}" +
                "&createdFrom=2026-02-01T00:00:00Z" +
                "&createdTo=2026-03-01T00:00:00Z&status=Draft");
            Assert.Equal(7, rangeFilter.TotalCount);
            Assert.Equal(7, rangeFilter.Items.Count);
            Assert.Contains(rangeFilter.Items, item => item.Id == atLowerBoundId);
            Assert.Contains(rangeFilter.Items, item => item.Id == insideBoundId);
            Assert.DoesNotContain(rangeFilter.Items, item => item.Id == atUpperBoundId);
            Assert.DoesNotContain(rangeFilter.Items, item => item.Id == afterUpperBoundId);
            Assert.All(paginationIds, id => Assert.Contains(rangeFilter.Items, item => item.Id == id));

            // --- Paginación estable con orden determinista (CreatedAtUtc desc, Id).
            string paginationSearch = Uri.EscapeDataString($"{prefix}-PAG");
            PurchaseOrderListPage pageOne = await ReadListAsync(
                client,
                $"/api/v1/purchase-orders?pageNumber=1&pageSize=2&searchTerm={paginationSearch}");
            PurchaseOrderListPage pageTwo = await ReadListAsync(
                client,
                $"/api/v1/purchase-orders?pageNumber=2&pageSize=2&searchTerm={paginationSearch}");
            PurchaseOrderListPage pageThree = await ReadListAsync(
                client,
                $"/api/v1/purchase-orders?pageNumber=3&pageSize=2&searchTerm={paginationSearch}");
            PurchaseOrderListPage allPages = await ReadListAsync(
                client,
                $"/api/v1/purchase-orders?pageNumber=1&pageSize=100&searchTerm={paginationSearch}");

            Assert.Equal(5, pageOne.TotalCount);
            Assert.Equal(2, pageOne.Items.Count);
            Assert.Equal(2, pageTwo.Items.Count);
            Assert.Single(pageThree.Items);

            var pagedIds = pageOne.Items.Select(i => i.Id)
                .Concat(pageTwo.Items.Select(i => i.Id))
                .Concat(pageThree.Items.Select(i => i.Id))
                .ToList();
            Assert.Equal(5, pagedIds.Count);
            Assert.Equal(5, pagedIds.Distinct().Count());
            Assert.Equal(paginationIds.OrderBy(id => id), pagedIds.OrderBy(id => id));

            IReadOnlyList<Guid> expectedOrderedIds = await ReadDatabasePurchaseOrderIdsOrderedAsync(
                tenantId,
                $"{prefix}-PAG");
            Assert.Equal(expectedOrderedIds, pagedIds);
            Assert.Equal(expectedOrderedIds, allPages.Items.Select(i => i.Id).ToList());

            // --- Valores inválidos: 400 con code estable.
            await AssertProblemCodeAsync(
                client,
                $"/api/v1/purchase-orders?pageNumber=0&pageSize=10&searchTerm={searchPrefix}",
                HttpStatusCode.BadRequest,
                "PurchaseOrder.PageNumberOutOfRange");
            await AssertProblemCodeAsync(
                client,
                $"/api/v1/purchase-orders?pageNumber=1&pageSize=0&searchTerm={searchPrefix}",
                HttpStatusCode.BadRequest,
                "PurchaseOrder.PageSizeOutOfRange");
            await AssertProblemCodeAsync(
                client,
                $"/api/v1/purchase-orders?pageNumber=1&pageSize=101&searchTerm={searchPrefix}",
                HttpStatusCode.BadRequest,
                "PurchaseOrder.PageSizeOutOfRange");
            await AssertProblemCodeAsync(
                client,
                $"/api/v1/purchase-orders?pageNumber=1&pageSize=10&searchTerm={new string('a', 101)}",
                HttpStatusCode.BadRequest,
                "PurchaseOrder.SearchTermTooLong");
            await AssertProblemCodeAsync(
                client,
                "/api/v1/purchase-orders?pageNumber=1&pageSize=10" +
                "&createdFrom=2026-06-02T00:00:00Z&createdTo=2026-06-01T00:00:00Z",
                HttpStatusCode.BadRequest,
                "PurchaseOrder.InvalidDateRange");

            // --- Summary: contadores reales por estado en una consulta agrupada.
            PurchaseOrderSummarySnapshot summary = await ReadSummaryAsync(client);
            Assert.Equal(18, summary.Total);
            Assert.Equal(14, summary.Draft);
            Assert.Equal(1, summary.Sent);
            Assert.Equal(1, summary.PartiallyReceived);
            Assert.Equal(1, summary.Received);
            Assert.Equal(1, summary.Cancelled);
            Assert.Equal(
                summary.Total,
                summary.Draft + summary.Sent + summary.PartiallyReceived + summary.Received + summary.Cancelled);

            // --- Send y Receive: la respuesta 200 devuelve los nombres reales resueltos por el
            // repositorio en una única lectura, sin textos vacíos ni búsquedas duplicadas.
            PurchaseOrderListItem sent = await SendPurchaseOrderAsync(client, order01Id);
            Assert.Equal(order01Id, sent.Id);
            Assert.Equal($"{prefix}-ORD-01", sent.OrderNumber);
            Assert.Equal($"{prefix} Proveedor Alfa", sent.SupplierName);
            Assert.Equal($"{prefix} Almacén A", sent.WarehouseName);
            Assert.Equal("Sent", sent.Status);

            PurchaseOrderListItem received = await ReceivePurchaseOrderAsync(
                client,
                order01Id,
                catalog.ProductId,
                receivedQuantity: 2m);
            Assert.Equal(order01Id, received.Id);
            Assert.Equal($"{prefix}-ORD-01", received.OrderNumber);
            Assert.Equal($"{prefix} Proveedor Alfa", received.SupplierName);
            Assert.Equal($"{prefix} Almacén A", received.WarehouseName);
            Assert.Equal("Received", received.Status);
        }
    }

    [Fact]
    public async Task PurchaseOrderListAndSummary_TenantB_MustNotSeeTenantAOrdersOrCounts_WithQueryFilterAndRls()
    {
        using var factory = new MsSqlWebApplicationFactory(_fixture.ConnectionString);
        var permissions = new[] { Permissions.PurchaseOrders.View };

        var (clientA, userA, _) = await AuthenticatedClientFactory.CreateAuthenticatedClientAsync(
            factory,
            permissions: permissions);
        var (clientB, userB, _) = await AuthenticatedClientFactory.CreateAuthenticatedClientAsync(
            factory,
            permissions: permissions);

        using (clientA)
        using (clientB)
        {
            Guid tenantAId = userA.TenantId ?? throw new InvalidOperationException("El usuario de prueba A debe pertenecer a un tenant.");
            Guid tenantBId = userB.TenantId ?? throw new InvalidOperationException("El usuario de prueba B debe pertenecer a un tenant.");
            string suffix = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
            string prefixA = $"ISOA{suffix}";
            string prefixB = $"ISOB{suffix}";

            PurchaseOrderCatalogData catalogA = await SeedCatalogAsync(_fixture, tenantAId, prefixA);
            PurchaseOrderCatalogData catalogB = await SeedCatalogAsync(_fixture, tenantBId, prefixB);

            IReadOnlyList<SeededPurchaseOrder> ordersA = await SeedPurchaseOrdersAsync(
                _fixture,
                tenantAId,
                catalogA.ProductId,
                new List<PurchaseOrderSpec>
                {
                    new($"{prefixA}-ORD-01", catalogA.SupplierAlfaId, catalogA.WarehouseAId, PurchaseOrderStatus.Draft),
                    new($"{prefixA}-ORD-02", catalogA.SupplierBetaId, catalogA.WarehouseBId, PurchaseOrderStatus.Sent)
                });
            IReadOnlyList<SeededPurchaseOrder> ordersB = await SeedPurchaseOrdersAsync(
                _fixture,
                tenantBId,
                catalogB.ProductId,
                new List<PurchaseOrderSpec>
                {
                    new($"{prefixB}-ORD-01", catalogB.SupplierAlfaId, catalogB.WarehouseAId, PurchaseOrderStatus.Draft)
                });

            // Tenant A ve exactamente sus dos órdenes y sus contadores reales por estado.
            PurchaseOrderListPage listA = await ReadListAsync(
                clientA,
                "/api/v1/purchase-orders?pageNumber=1&pageSize=100");
            Assert.Equal(2, listA.TotalCount);
            Assert.Equal(2, listA.Items.Count);
            Assert.Contains(listA.Items, item => item.Id == ordersA[0].Id && item.Status == "Draft");
            Assert.Contains(listA.Items, item => item.Id == ordersA[1].Id && item.Status == "Sent");

            PurchaseOrderSummarySnapshot summaryA = await ReadSummaryAsync(clientA);
            Assert.Equal(2, summaryA.Total);
            Assert.Equal(1, summaryA.Draft);
            Assert.Equal(1, summaryA.Sent);
            Assert.Equal(0, summaryA.PartiallyReceived);
            Assert.Equal(0, summaryA.Received);
            Assert.Equal(0, summaryA.Cancelled);

            // Tenant B no ve órdenes de Tenant A ni por listado ni por búsqueda.
            PurchaseOrderListPage listB = await ReadListAsync(
                clientB,
                "/api/v1/purchase-orders?pageNumber=1&pageSize=100");
            Assert.Equal(1, listB.TotalCount);
            PurchaseOrderListItem onlyB = Assert.Single(listB.Items);
            Assert.Equal(ordersB[0].Id, onlyB.Id);
            Assert.DoesNotContain(listB.Items, item => item.Id == ordersA[0].Id || item.Id == ordersA[1].Id);

            PurchaseOrderListPage searchAFromB = await ReadListAsync(
                clientB,
                $"/api/v1/purchase-orders?pageNumber=1&pageSize=100&searchTerm={Uri.EscapeDataString(prefixA)}");
            Assert.Equal(0, searchAFromB.TotalCount);
            Assert.Empty(searchAFromB.Items);

            // El summary de Tenant B solo agrega sus filas (si hubiera fuga serían 3, no 1).
            PurchaseOrderSummarySnapshot summaryB = await ReadSummaryAsync(clientB);
            Assert.Equal(1, summaryB.Total);
            Assert.Equal(1, summaryB.Draft);
            Assert.Equal(0, summaryB.Sent);
            Assert.Equal(0, summaryB.PartiallyReceived);
            Assert.Equal(0, summaryB.Received);
            Assert.Equal(0, summaryB.Cancelled);

            // Verificación directa contra SQL Server en contexto de Tenant B:
            // 1) EF Global Query Filter: la consulta LINQ sobre PurchaseOrders no devuelve filas de A.
            using var dbB = _fixture.CreateDbContext(tenantBId);
            var efOrders = await dbB.PurchaseOrders.AsNoTracking().ToListAsync();
            Assert.Single(efOrders);
            PurchaseOrder efB = efOrders[0];
            Assert.Equal(ordersB[0].Id, efB.Id);
            Assert.Equal(tenantBId, efB.TenantId);
            Assert.All(efOrders, order => Assert.Equal(tenantBId, order.TenantId));
            Assert.DoesNotContain(efOrders, order => order.Id == ordersA[0].Id || order.Id == ordersA[1].Id);

            // 2) RLS en el motor: SQL crudo sin WHERE solo devuelve filas de Tenant B.
            await dbB.Database.OpenConnectionAsync();
            var connection = dbB.Database.GetDbConnection();
            var rawOrders = new List<(Guid Id, Guid TenantId, string OrderNumber)>();
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT Id, TenantId, OrderNumber FROM PurchaseOrders";
                using var reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    rawOrders.Add((reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2)));
                }
            }

            Assert.Contains(rawOrders, row => row.Id == ordersB[0].Id && row.TenantId == tenantBId);
            Assert.All(rawOrders, row => Assert.Equal(tenantBId, row.TenantId));
            Assert.DoesNotContain(rawOrders, row => row.TenantId == tenantAId);
            Assert.DoesNotContain(rawOrders, row => row.Id == ordersA[0].Id || row.Id == ordersA[1].Id);
        }
    }

    private sealed record PurchaseOrderSpec(
        string OrderNumber,
        Guid SupplierId,
        Guid WarehouseId,
        PurchaseOrderStatus Status);

    private sealed record SeededPurchaseOrder(Guid Id, string OrderNumber);

    private sealed record PurchaseOrderCatalogData(
        Guid SupplierAlfaId,
        Guid SupplierBetaId,
        Guid SupplierPercentId,
        Guid SupplierPercentTrapId,
        Guid SupplierUnderscoreId,
        Guid SupplierUnderscoreTrapId,
        Guid WarehouseAId,
        Guid WarehouseBId,
        Guid ProductId);

    private sealed record PurchaseOrderListItem(
        Guid Id,
        string OrderNumber,
        string SupplierName,
        string WarehouseName,
        string Status);

    private sealed record PurchaseOrderListPage(IReadOnlyList<PurchaseOrderListItem> Items, int TotalCount);

    private sealed record PurchaseOrderSummarySnapshot(
        int Total,
        int Draft,
        int Sent,
        int PartiallyReceived,
        int Received,
        int Cancelled);

    private static async Task<PurchaseOrderCatalogData> SeedCatalogAsync(
        MsSqlTestFixture fixture,
        Guid tenantId,
        string prefix)
    {
        using var db = fixture.CreateDbContext(tenantId);

        var category = Category.Create(tenantId, $"Cat-{prefix}", "Categoría de prueba", TimeProvider.System);
        var product = Product.Create(
            tenantId,
            $"Producto-{prefix}",
            Sku.Create($"SKU-{prefix}"),
            Money.Create(10m, "USD"),
            category.Id,
            TimeProvider.System);

        var branch = Branch.Create(
            tenantId,
            $"Sucursal-{prefix}",
            Address.Create("Av. Prueba 100", "Lima", "15001", "PE"),
            TimeProvider.System);

        var warehouseA = Warehouse.Create(tenantId, branch.Id, $"{prefix} Almacén A", isDefault: true, timeProvider: TimeProvider.System);
        var warehouseB = Warehouse.Create(tenantId, branch.Id, $"{prefix} Almacén B", isDefault: false, timeProvider: TimeProvider.System);

        Supplier supplierAlfa = CreateSupplier(tenantId, $"{prefix} Proveedor Alfa", $"{prefix}A");
        Supplier supplierBeta = CreateSupplier(tenantId, $"{prefix} Proveedor Beta", $"{prefix}B");
        Supplier supplierPercent = CreateSupplier(tenantId, $"{prefix} Cien% Cobre", $"{prefix}C");
        Supplier supplierPercentTrap = CreateSupplier(tenantId, $"{prefix} CienX Cobre", $"{prefix}D");
        Supplier supplierUnderscore = CreateSupplier(tenantId, $"{prefix} Guion_Jo", $"{prefix}E");
        Supplier supplierUnderscoreTrap = CreateSupplier(tenantId, $"{prefix} GuionXJo", $"{prefix}F");

        db.Categories.Add(category);
        db.Products.Add(product);
        db.Branches.Add(branch);
        db.Warehouses.AddRange(warehouseA, warehouseB);
        db.Suppliers.AddRange(
            supplierAlfa,
            supplierBeta,
            supplierPercent,
            supplierPercentTrap,
            supplierUnderscore,
            supplierUnderscoreTrap);

        await db.SaveChangesAsync();

        return new PurchaseOrderCatalogData(
            supplierAlfa.Id,
            supplierBeta.Id,
            supplierPercent.Id,
            supplierPercentTrap.Id,
            supplierUnderscore.Id,
            supplierUnderscoreTrap.Id,
            warehouseA.Id,
            warehouseB.Id,
            product.Id);
    }

    private static Supplier CreateSupplier(Guid tenantId, string name, string taxId)
    {
        return Supplier.Create(
            tenantId,
            name,
            TaxId.Create(taxId, "PE"),
            Address.Create("Av. Prueba 100", "Lima", "15001", "PE"),
            "Contacto Prueba",
            $"{taxId.ToLowerInvariant()}@example.com",
            "+51999999999",
            TimeProvider.System);
    }

    private static async Task<IReadOnlyList<SeededPurchaseOrder>> SeedPurchaseOrdersAsync(
        MsSqlTestFixture fixture,
        Guid tenantId,
        Guid productId,
        IReadOnlyList<PurchaseOrderSpec> specs)
    {
        using var db = fixture.CreateDbContext(tenantId);
        var orders = new List<PurchaseOrder>(specs.Count);

        foreach (PurchaseOrderSpec spec in specs)
        {
            var lines = new List<(Guid ProductId, decimal Quantity, Money UnitCost)>
            {
                (productId, 2m, Money.Create(10m, "USD"))
            };

            PurchaseOrder order = PurchaseOrder.Create(
                tenantId,
                spec.SupplierId,
                spec.WarehouseId,
                spec.OrderNumber,
                lines,
                TimeProvider.System);

            switch (spec.Status)
            {
                case PurchaseOrderStatus.Draft:
                    break;
                case PurchaseOrderStatus.Sent:
                    order.Send(TimeProvider.System);
                    break;
                case PurchaseOrderStatus.PartiallyReceived:
                    order.Send(TimeProvider.System);
                    order.ReceiveLines([(productId, 1m)], TimeProvider.System);
                    break;
                case PurchaseOrderStatus.Received:
                    order.Send(TimeProvider.System);
                    order.ReceiveLines([(productId, 2m)], TimeProvider.System);
                    break;
                case PurchaseOrderStatus.Cancelled:
                    order.Cancel(TimeProvider.System);
                    break;
                default:
                    throw new InvalidOperationException($"Estado de semilla no soportado: {spec.Status}.");
            }

            orders.Add(order);
        }

        db.PurchaseOrders.AddRange(orders);
        await db.SaveChangesAsync();

        return orders
            .Select(order => new SeededPurchaseOrder(order.Id, order.OrderNumber))
            .ToList();
    }

    private static async Task<PurchaseOrderListPage> ReadListAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(
            response.StatusCode == HttpStatusCode.OK,
            $"GET {url} devolvió {(int)response.StatusCode}: {body}");

        using var document = JsonDocument.Parse(body);
        JsonElement root = document.RootElement;
        Assert.True(
            root.TryGetProperty("items", out JsonElement itemsElement),
            $"GET {url} no devolvió la propiedad 'items': {body}");
        Assert.True(
            root.TryGetProperty("totalCount", out JsonElement totalCountElement),
            $"GET {url} no devolvió la propiedad 'totalCount': {body}");

        var items = new List<PurchaseOrderListItem>();
        foreach (JsonElement item in itemsElement.EnumerateArray())
        {
            Assert.True(item.TryGetProperty("id", out JsonElement idElement), $"El item no incluye 'id': {body}");
            Assert.True(item.TryGetProperty("orderNumber", out JsonElement orderNumberElement), $"El item no incluye 'orderNumber': {body}");
            Assert.True(item.TryGetProperty("supplierName", out JsonElement supplierNameElement), $"El item no incluye 'supplierName': {body}");
            Assert.True(item.TryGetProperty("warehouseName", out JsonElement warehouseNameElement), $"El item no incluye 'warehouseName': {body}");
            Assert.True(item.TryGetProperty("status", out JsonElement statusElement), $"El item no incluye 'status': {body}");

            items.Add(new PurchaseOrderListItem(
                idElement.GetGuid(),
                orderNumberElement.GetString()!,
                supplierNameElement.GetString()!,
                warehouseNameElement.GetString()!,
                statusElement.GetString()!));
        }

        return new PurchaseOrderListPage(items, totalCountElement.GetInt32());
    }

    private static async Task<PurchaseOrderListItem> SendPurchaseOrderAsync(HttpClient client, Guid orderId)
    {
        using HttpResponseMessage response = await client.PatchAsync(
            $"/api/v1/purchase-orders/{orderId}/send",
            content: null);
        return await ReadPurchaseOrderActionResponseAsync(response, "send", orderId);
    }

    private static async Task<PurchaseOrderListItem> ReceivePurchaseOrderAsync(
        HttpClient client,
        Guid orderId,
        Guid productId,
        decimal receivedQuantity)
    {
        var payload = new
        {
            lines = new[]
            {
                new
                {
                    productId,
                    receivedQuantity
                }
            }
        };

        using HttpResponseMessage response = await client.PatchAsync(
            $"/api/v1/purchase-orders/{orderId}/receive",
            JsonContent.Create(payload));
        return await ReadPurchaseOrderActionResponseAsync(response, "receive", orderId);
    }

    private static async Task<PurchaseOrderListItem> ReadPurchaseOrderActionResponseAsync(
        HttpResponseMessage response,
        string action,
        Guid orderId)
    {
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(
            response.StatusCode == HttpStatusCode.OK,
            $"PATCH /api/v1/purchase-orders/{orderId}/{action} devolvió {(int)response.StatusCode}: {body}");

        using var document = JsonDocument.Parse(body);
        JsonElement root = document.RootElement;
        Assert.True(root.TryGetProperty("id", out JsonElement idElement), $"La respuesta de {action} no incluye 'id': {body}");
        Assert.True(root.TryGetProperty("orderNumber", out JsonElement orderNumberElement), $"La respuesta de {action} no incluye 'orderNumber': {body}");
        Assert.True(root.TryGetProperty("supplierName", out JsonElement supplierNameElement), $"La respuesta de {action} no incluye 'supplierName': {body}");
        Assert.True(root.TryGetProperty("warehouseName", out JsonElement warehouseNameElement), $"La respuesta de {action} no incluye 'warehouseName': {body}");
        Assert.True(root.TryGetProperty("status", out JsonElement statusElement), $"La respuesta de {action} no incluye 'status': {body}");

        return new PurchaseOrderListItem(
            idElement.GetGuid(),
            orderNumberElement.GetString()!,
            supplierNameElement.GetString()!,
            warehouseNameElement.GetString()!,
            statusElement.GetString()!);
    }

    private static async Task<PurchaseOrderSummarySnapshot> ReadSummaryAsync(HttpClient client)
    {
        var response = await client.GetAsync("/api/v1/purchase-orders/summary");
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(
            response.StatusCode == HttpStatusCode.OK,
            $"GET /api/v1/purchase-orders/summary devolvió {(int)response.StatusCode}: {body}");

        using var document = JsonDocument.Parse(body);
        JsonElement root = document.RootElement;
        return new PurchaseOrderSummarySnapshot(
            ReadRequiredInt(root, "total", body),
            ReadRequiredInt(root, "draft", body),
            ReadRequiredInt(root, "sent", body),
            ReadRequiredInt(root, "partiallyReceived", body),
            ReadRequiredInt(root, "received", body),
            ReadRequiredInt(root, "cancelled", body));
    }

    private static int ReadRequiredInt(JsonElement root, string propertyName, string body)
    {
        Assert.True(
            root.TryGetProperty(propertyName, out JsonElement element),
            $"La respuesta de summary no incluye '{propertyName}': {body}");
        return element.GetInt32();
    }

    private static async Task AssertProblemCodeAsync(
        HttpClient client,
        string url,
        HttpStatusCode expectedStatus,
        string expectedCode)
    {
        var response = await client.GetAsync(url);
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(
            response.StatusCode == expectedStatus,
            $"GET {url} devolvió {(int)response.StatusCode}; se esperaba {(int)expectedStatus}: {body}");

        using var document = JsonDocument.Parse(body);
        Assert.True(
            document.RootElement.TryGetProperty("code", out JsonElement codeElement),
            $"El ProblemDetails de {url} no incluye 'code': {body}");
        Assert.Equal(expectedCode, codeElement.GetString());
    }

    private async Task SetPurchaseOrderCreatedAtUtcAsync(Guid tenantId, Guid orderId, DateTime createdAtUtc)
    {
        using var db = _fixture.CreateDbContext(tenantId);

        int updated = await db.PurchaseOrders
            .Where(order => order.Id == orderId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(order => order.CreatedAtUtc, createdAtUtc));

        Assert.Equal(1, updated);
    }

    private async Task<IReadOnlyList<Guid>> ReadDatabasePurchaseOrderIdsOrderedAsync(
        Guid tenantId,
        string orderNumberPrefix)
    {
        using var db = _fixture.CreateDbContext(tenantId);

        return await db.PurchaseOrders
            .AsNoTracking()
            .Where(order => order.OrderNumber.StartsWith(orderNumberPrefix))
            .OrderByDescending(order => order.CreatedAtUtc)
            .ThenBy(order => order.Id)
            .Select(order => order.Id)
            .ToListAsync();
    }
}
