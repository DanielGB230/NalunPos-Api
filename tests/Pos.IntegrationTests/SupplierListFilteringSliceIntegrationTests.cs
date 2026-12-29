using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pos.Application.Common.Authorization;
using Pos.Domain.Entities;
using Pos.Domain.ValueObjects;
using Pos.IntegrationTests.Fixtures;
using Xunit;

namespace Pos.IntegrationTests;

/// <summary>
/// Pruebas de integración reales contra SQL Server para el listado y el resumen de Proveedores:
/// filtros de servidor (búsqueda escapada y estado), paginación estable con desempate por Id,
/// códigos de error estables, contadores agregados y aislamiento cross-tenant. Sin mocks.
/// </summary>
[Collection("IntegrationTests")]
public class SupplierListFilteringSliceIntegrationTests
{
    private readonly MsSqlTestFixture _fixture;

    public SupplierListFilteringSliceIntegrationTests(MsSqlTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task SupplierListAndSummary_FilterBySearchStatusAndPaginate_AgainstSqlServer()
    {
        using var factory = new MsSqlWebApplicationFactory(_fixture.ConnectionString);
        var (client, user, _) = await AuthenticatedClientFactory.CreateAuthenticatedClientAsync(
            factory,
            permissions: [Permissions.Suppliers.View]);

        using (client)
        {
            Guid tenantId = user.TenantId ?? throw new InvalidOperationException("El usuario de prueba debe pertenecer a un tenant.");
            string suffix = Guid.NewGuid().ToString("N")[..8];
            string prefix = $"PRV{suffix}";

            // 5 proveedores Pag + 2 con el mismo nombre para verificar el desempate por Id +
            // 1 inactivo + 4 de búsqueda literal (% y _) + 2 de búsqueda literal de '['.
            var specs = new List<(string Name, bool IsActive)>
            {
                ($"{prefix} Pag 01", true),
                ($"{prefix} Pag 02", true),
                ($"{prefix} Pag 03", true),
                ($"{prefix} Pag 04", true),
                ($"{prefix} Pag 05", true),
                ($"{prefix} Empate", true),
                ($"{prefix} Empate", true),
                ($"{prefix} Delta Inactiva", false),
                ($"{prefix} Cien% Cobre", true),
                ($"{prefix} CienX Cobre", true),
                ($"{prefix} Guion_Jo", true),
                ($"{prefix} GuionXJo", true),
                ($"{prefix} Corchete[1]", true),
                ($"{prefix} Corchete1", true)
            };

            IReadOnlyList<Guid> ids = await SeedSuppliersAsync(_fixture, tenantId, prefix, specs);
            Guid inactiveId = ids[7];
            Guid percentLiteralId = ids[8];
            Guid underscoreLiteralId = ids[10];
            Guid bracketLiteralId = ids[12];

            string searchPrefix = Uri.EscapeDataString(prefix);
            string listBase = "/api/v1/suppliers?pageNumber=1&pageSize=5";

            // --- Más de una página: totalCount exacto y página acotada por pageSize.
            SupplierListPage firstPage = await ReadListAsync(
                client,
                $"{listBase}&searchTerm={searchPrefix}");
            Assert.Equal(14, firstPage.TotalCount);
            Assert.Equal(5, firstPage.Items.Count);
            Assert.True(firstPage.TotalCount > firstPage.Items.Count);

            // --- Filtro por estado: solo ese estado y totalCount correcto.
            SupplierListPage activeFilter = await ReadListAsync(
                client,
                "/api/v1/suppliers?pageNumber=1&pageSize=100" +
                $"&searchTerm={searchPrefix}&isActive=true");
            Assert.Equal(13, activeFilter.TotalCount);
            Assert.Equal(13, activeFilter.Items.Count);
            Assert.All(activeFilter.Items, item => Assert.True(item.IsActive));

            SupplierListPage inactiveFilter = await ReadListAsync(
                client,
                "/api/v1/suppliers?pageNumber=1&pageSize=100" +
                $"&searchTerm={searchPrefix}&isActive=false");
            Assert.Equal(1, inactiveFilter.TotalCount);
            SupplierListItem onlyInactive = Assert.Single(inactiveFilter.Items);
            Assert.Equal(inactiveId, onlyInactive.Id);
            Assert.False(onlyInactive.IsActive);

            // --- %, _ y [ se buscan literalmente (si no, devolverían trampas con X o 0 filas).
            SupplierListPage percentSearch = await ReadListAsync(
                client,
                "/api/v1/suppliers?pageNumber=1&pageSize=100" +
                $"&searchTerm={Uri.EscapeDataString($"{prefix} Cien%")}");
            Assert.Equal(1, percentSearch.TotalCount);
            SupplierListItem onlyPercent = Assert.Single(percentSearch.Items);
            Assert.Equal(percentLiteralId, onlyPercent.Id);

            SupplierListPage underscoreSearch = await ReadListAsync(
                client,
                "/api/v1/suppliers?pageNumber=1&pageSize=100" +
                $"&searchTerm={Uri.EscapeDataString($"{prefix} Guion_Jo")}");
            Assert.Equal(1, underscoreSearch.TotalCount);
            SupplierListItem onlyUnderscore = Assert.Single(underscoreSearch.Items);
            Assert.Equal(underscoreLiteralId, onlyUnderscore.Id);

            SupplierListPage bracketSearch = await ReadListAsync(
                client,
                "/api/v1/suppliers?pageNumber=1&pageSize=100" +
                $"&searchTerm={Uri.EscapeDataString($"{prefix} Corchete[1]")}");
            Assert.Equal(1, bracketSearch.TotalCount);
            SupplierListItem onlyBracket = Assert.Single(bracketSearch.Items);
            Assert.Equal(bracketLiteralId, onlyBracket.Id);

            // --- Paginación estable con orden determinista (Name, Id): sin repetir ni saltar filas.
            string pagSearch = Uri.EscapeDataString($"{prefix} Pag");
            SupplierListPage pageOne = await ReadListAsync(
                client,
                $"/api/v1/suppliers?pageNumber=1&pageSize=2&searchTerm={pagSearch}");
            SupplierListPage pageTwo = await ReadListAsync(
                client,
                $"/api/v1/suppliers?pageNumber=2&pageSize=2&searchTerm={pagSearch}");
            SupplierListPage pageThree = await ReadListAsync(
                client,
                $"/api/v1/suppliers?pageNumber=3&pageSize=2&searchTerm={pagSearch}");

            Assert.Equal(5, pageOne.TotalCount);
            Assert.Equal(2, pageOne.Items.Count);
            Assert.Equal(2, pageTwo.Items.Count);
            Assert.Single(pageThree.Items);

            var pagedIds = pageOne.Items.Select(i => i.Id)
                .Concat(pageTwo.Items.Select(i => i.Id))
                .Concat(pageThree.Items.Select(i => i.Id))
                .ToList();
            Assert.Equal(5, pagedIds.Distinct().Count());

            var actualPagedNames = pageOne.Items.Select(i => i.Name)
                .Concat(pageTwo.Items.Select(i => i.Name))
                .Concat(pageThree.Items.Select(i => i.Name))
                .ToList();
            IReadOnlyList<string> expectedNames = await ReadDatabaseSupplierNamesOrderedAsync(tenantId, $"{prefix} Pag");
            Assert.Equal(expectedNames, actualPagedNames);

            // --- Desempate por Id con nombres idénticos: el orden coincide con SQL (Name, Id).
            string tieSearch = Uri.EscapeDataString($"{prefix} Empate");
            SupplierListPage tiePageOne = await ReadListAsync(
                client,
                $"/api/v1/suppliers?pageNumber=1&pageSize=1&searchTerm={tieSearch}");
            SupplierListPage tiePageTwo = await ReadListAsync(
                client,
                $"/api/v1/suppliers?pageNumber=2&pageSize=1&searchTerm={tieSearch}");
            IReadOnlyList<Guid> expectedTieIds = await ReadDatabaseSupplierIdsOrderedAsync(tenantId, $"{prefix} Empate");
            Assert.Equal(2, expectedTieIds.Count);
            Assert.Equal(expectedTieIds[0], tiePageOne.Items[0].Id);
            Assert.Equal(expectedTieIds[1], tiePageTwo.Items[0].Id);

            // --- Valores inválidos: 400 con code estable.
            await AssertProblemCodeAsync(
                client,
                $"/api/v1/suppliers?pageNumber=0&pageSize=10&searchTerm={searchPrefix}",
                HttpStatusCode.BadRequest,
                "Supplier.PageNumberOutOfRange");
            await AssertProblemCodeAsync(
                client,
                $"/api/v1/suppliers?pageNumber=1&pageSize=0&searchTerm={searchPrefix}",
                HttpStatusCode.BadRequest,
                "Supplier.PageSizeOutOfRange");
            await AssertProblemCodeAsync(
                client,
                $"/api/v1/suppliers?pageNumber=1&pageSize=101&searchTerm={searchPrefix}",
                HttpStatusCode.BadRequest,
                "Supplier.PageSizeOutOfRange");
            await AssertProblemCodeAsync(
                client,
                $"/api/v1/suppliers?pageNumber=1&pageSize=10&searchTerm={new string('a', 101)}",
                HttpStatusCode.BadRequest,
                "Supplier.SearchTermTooLong");

            // --- Summary: una consulta agrupada que coincide con los conteos exactos.
            SupplierSummarySnapshot summary = await ReadSummaryAsync(client);
            Assert.Equal(14, summary.Total);
            Assert.Equal(13, summary.Active);
            Assert.Equal(1, summary.Inactive);
            Assert.Equal(summary.Total, summary.Active + summary.Inactive);
        }
    }

    [Fact]
    public async Task SupplierListAndSummary_TenantB_MustNotSeeTenantASuppliersOrCounts_WithQueryFilterAndRls()
    {
        using var factory = new MsSqlWebApplicationFactory(_fixture.ConnectionString);
        var permissions = new[] { Permissions.Suppliers.View };

        var (clientA, userA, _) = await AuthenticatedClientFactory.CreateAuthenticatedClientAsync(
            factory, permissions: permissions);
        var (clientB, userB, _) = await AuthenticatedClientFactory.CreateAuthenticatedClientAsync(
            factory, permissions: permissions);

        using (clientA)
        using (clientB)
        {
            Guid tenantAId = userA.TenantId ?? throw new InvalidOperationException("El usuario de prueba A debe pertenecer a un tenant.");
            Guid tenantBId = userB.TenantId ?? throw new InvalidOperationException("El usuario de prueba B debe pertenecer a un tenant.");
            string suffix = Guid.NewGuid().ToString("N")[..8];
            string prefixA = $"ISOA{suffix}";
            string prefixB = $"ISOB{suffix}";

            IReadOnlyList<Guid> idsA = await SeedSuppliersAsync(
                _fixture,
                tenantAId,
                $"TA{suffix}",
                new List<(string Name, bool IsActive)>
                {
                    ($"{prefixA} Activa 1", true),
                    ($"{prefixA} Activa 2", true),
                    ($"{prefixA} Inactiva", false)
                });
            IReadOnlyList<Guid> idsB = await SeedSuppliersAsync(
                _fixture,
                tenantBId,
                $"TB{suffix}",
                new List<(string Name, bool IsActive)> { ($"{prefixB} Única", true) });

            // Tenant A ve exactamente sus tres proveedores y sus contadores reales.
            SupplierListPage listA = await ReadListAsync(clientA, "/api/v1/suppliers?pageNumber=1&pageSize=100");
            Assert.Equal(3, listA.TotalCount);
            Assert.Equal(3, listA.Items.Count);
            Assert.All(idsA, id => Assert.Contains(listA.Items, item => item.Id == id));
            SupplierSummarySnapshot summaryA = await ReadSummaryAsync(clientA);
            Assert.Equal(3, summaryA.Total);
            Assert.Equal(2, summaryA.Active);
            Assert.Equal(1, summaryA.Inactive);

            // Tenant B no ve proveedores de Tenant A ni por listado ni por búsqueda.
            SupplierListPage listB = await ReadListAsync(clientB, "/api/v1/suppliers?pageNumber=1&pageSize=100");
            Assert.Equal(1, listB.TotalCount);
            SupplierListItem onlyB = Assert.Single(listB.Items);
            Assert.Equal(idsB[0], onlyB.Id);
            Assert.DoesNotContain(listB.Items, item => idsA.Contains(item.Id));

            SupplierListPage searchAFromB = await ReadListAsync(
                clientB,
                $"/api/v1/suppliers?pageNumber=1&pageSize=100&searchTerm={Uri.EscapeDataString(prefixA)}");
            Assert.Equal(0, searchAFromB.TotalCount);
            Assert.Empty(searchAFromB.Items);

            // El summary de Tenant B solo agrega sus filas (si hubiera fuga serían 4, no 1).
            SupplierSummarySnapshot summaryB = await ReadSummaryAsync(clientB);
            Assert.Equal(1, summaryB.Total);
            Assert.Equal(1, summaryB.Active);
            Assert.Equal(0, summaryB.Inactive);

            // Verificación directa contra SQL Server en contexto de Tenant B:
            // 1) EF Global Query Filter: la consulta LINQ sobre Suppliers no devuelve filas de A.
            using var dbB = _fixture.CreateDbContext(tenantBId);
            var efSuppliers = await dbB.Suppliers.AsNoTracking().ToListAsync();
            Assert.Single(efSuppliers);
            Supplier efB = efSuppliers[0];
            Assert.Equal(idsB[0], efB.Id);
            Assert.Equal(tenantBId, efB.TenantId);
            Assert.All(efSuppliers, supplier => Assert.Equal(tenantBId, supplier.TenantId));
            Assert.DoesNotContain(efSuppliers, supplier => idsA.Contains(supplier.Id));

            // 2) RLS en el motor: SQL crudo sin WHERE solo devuelve filas de Tenant B.
            await dbB.Database.OpenConnectionAsync();
            var connection = dbB.Database.GetDbConnection();
            var rawSuppliers = new List<(Guid Id, Guid TenantId, string Name)>();
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT Id, TenantId, Name FROM Suppliers";
                using var reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    rawSuppliers.Add((reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2)));
                }
            }

            Assert.Contains(rawSuppliers, row => row.Id == idsB[0] && row.TenantId == tenantBId);
            Assert.All(rawSuppliers, row => Assert.Equal(tenantBId, row.TenantId));
            Assert.DoesNotContain(rawSuppliers, row => row.TenantId == tenantAId);
            Assert.DoesNotContain(rawSuppliers, row => idsA.Contains(row.Id));
        }
    }

    private sealed record SupplierListItem(Guid Id, string Name, bool IsActive);

    private sealed record SupplierListPage(IReadOnlyList<SupplierListItem> Items, int TotalCount);

    private sealed record SupplierSummarySnapshot(int Total, int Active, int Inactive);

    private static async Task<IReadOnlyList<Guid>> SeedSuppliersAsync(
        MsSqlTestFixture fixture,
        Guid tenantId,
        string taxIdPrefix,
        List<(string Name, bool IsActive)> specs)
    {
        using var db = fixture.CreateDbContext(tenantId);
        var suppliers = new List<Supplier>(specs.Count);

        for (int i = 0; i < specs.Count; i++)
        {
            (string name, bool isActive) = specs[i];
            string taxId = $"{taxIdPrefix}{i.ToString("D2", CultureInfo.InvariantCulture)}";
            var supplier = Supplier.Create(
                tenantId,
                name,
                TaxId.Create(taxId, "PE"),
                Address.Create("Av. Prueba 100", "Lima", "15001", "PE"),
                "Contacto Prueba",
                $"proveedor{i.ToString("D2", CultureInfo.InvariantCulture)}@example.com",
                "+51999999999",
                TimeProvider.System);

            if (!isActive)
            {
                supplier.Deactivate(TimeProvider.System);
            }

            suppliers.Add(supplier);
        }

        db.Suppliers.AddRange(suppliers);
        await db.SaveChangesAsync();

        return suppliers.Select(supplier => supplier.Id).ToList();
    }

    private static async Task<SupplierListPage> ReadListAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(
            response.StatusCode == HttpStatusCode.OK,
            $"GET {url} devolvió {(int)response.StatusCode}: {body}");

        using var document = JsonDocument.Parse(body);
        var items = document.RootElement.GetProperty("items")
            .EnumerateArray()
            .Select(item => new SupplierListItem(
                item.GetProperty("id").GetGuid(),
                item.GetProperty("name").GetString()!,
                item.GetProperty("isActive").GetBoolean()))
            .ToList();

        return new SupplierListPage(items, document.RootElement.GetProperty("totalCount").GetInt32());
    }

    private static async Task<SupplierSummarySnapshot> ReadSummaryAsync(HttpClient client)
    {
        var response = await client.GetAsync("/api/v1/suppliers/summary");
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(
            response.StatusCode == HttpStatusCode.OK,
            $"GET /api/v1/suppliers/summary devolvió {(int)response.StatusCode}: {body}");

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        return new SupplierSummarySnapshot(
            root.GetProperty("total").GetInt32(),
            root.GetProperty("active").GetInt32(),
            root.GetProperty("inactive").GetInt32());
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
            document.RootElement.TryGetProperty("code", out var codeElement),
            $"El ProblemDetails de {url} no incluye 'code': {body}");
        Assert.Equal(expectedCode, codeElement.GetString());
    }

    private async Task<IReadOnlyList<string>> ReadDatabaseSupplierNamesOrderedAsync(
        Guid tenantId,
        string namePrefix)
    {
        using var db = _fixture.CreateDbContext(tenantId);

        return await db.Suppliers
            .AsNoTracking()
            .Where(supplier => supplier.Name.StartsWith(namePrefix))
            .OrderBy(supplier => supplier.Name)
            .ThenBy(supplier => supplier.Id)
            .Select(supplier => supplier.Name)
            .ToListAsync();
    }

    private async Task<IReadOnlyList<Guid>> ReadDatabaseSupplierIdsOrderedAsync(
        Guid tenantId,
        string exactName)
    {
        using var db = _fixture.CreateDbContext(tenantId);

        return await db.Suppliers
            .AsNoTracking()
            .Where(supplier => supplier.Name == exactName)
            .OrderBy(supplier => supplier.Name)
            .ThenBy(supplier => supplier.Id)
            .Select(supplier => supplier.Id)
            .ToListAsync();
    }
}
