using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pos.Api.Contracts.Requests;
using Pos.Application.Common.Authorization;
using Pos.IntegrationTests.Fixtures;
using Xunit;

namespace Pos.IntegrationTests;

/// <summary>
/// Pruebas de integración reales contra SQL Server para el listado de Productos:
/// filtro de rango [createdFrom, createdTo) combinado con búsqueda, categoría, estado y
/// paginación, rechazo de rango inválido y aislamiento cross-tenant. Sin mocks.
/// </summary>
[Collection("IntegrationTests")]
public class ProductListFilteringSliceIntegrationTests
{
    private static readonly string[] RequiredPermissions =
    [
        Permissions.Categories.Create,
        Permissions.Products.Create,
        Permissions.Products.Update,
        Permissions.Products.View
    ];

    private readonly MsSqlTestFixture _fixture;

    public ProductListFilteringSliceIntegrationTests(MsSqlTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task ProductList_FilterByCreatedRange_CombinesWithSearchCategoryStatusAndPagination_AndRejectsInvalidRange_AgainstSqlServer()
    {
        using var factory = new MsSqlWebApplicationFactory(_fixture.ConnectionString);
        var (client, user, _) = await AuthenticatedClientFactory.CreateAuthenticatedClientAsync(
            factory,
            permissions: RequiredPermissions);
        Guid tenantId = user.TenantId
            ?? throw new InvalidOperationException("El usuario de prueba debe pertenecer a un tenant.");

        using (client)
        {
            string suffix = Guid.NewGuid().ToString("N")[..8];
            string prefix = $"PRNG{suffix}";

            Guid categoryA = await CreateCategoryAsync(client, $"{prefix} Cat A");
            Guid categoryB = await CreateCategoryAsync(client, $"{prefix} Cat B");

            Guid atFrom = await CreateProductAsync(client, $"{prefix} Alfa", categoryA);
            Guid insideOne = await CreateProductAsync(client, $"{prefix} Beta", categoryA);
            Guid insideTwo = await CreateProductAsync(client, $"{prefix} Gamma", categoryA);
            Guid inactiveInside = await CreateProductAsync(client, $"{prefix} Delta", categoryA);
            Guid otherCategoryInside = await CreateProductAsync(client, $"{prefix} Epsilon", categoryB);
            Guid atTo = await CreateProductAsync(client, $"{prefix} Zeta", categoryA);
            Guid afterTo = await CreateProductAsync(client, $"{prefix} Eta", categoryA);

            await DeactivateProductAsync(client, inactiveInside);

            DateTime from = new(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc);
            DateTime middle = new(2026, 2, 15, 12, 0, 0, DateTimeKind.Utc);
            DateTime to = new(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);

            await SetProductCreatedAtUtcAsync(tenantId, atFrom, from);
            await SetProductCreatedAtUtcAsync(tenantId, insideOne, middle);
            await SetProductCreatedAtUtcAsync(tenantId, insideTwo, middle.AddHours(1));
            await SetProductCreatedAtUtcAsync(tenantId, inactiveInside, middle);
            await SetProductCreatedAtUtcAsync(tenantId, otherCategoryInside, middle);
            await SetProductCreatedAtUtcAsync(tenantId, atTo, to);
            await SetProductCreatedAtUtcAsync(tenantId, afterTo, to.AddDays(1));

            string rangeQuery =
                "/api/v1/products?pageNumber=1&pageSize=100" +
                $"&searchTerm={Uri.EscapeDataString(prefix)}" +
                $"&categoryId={categoryA}" +
                "&isActive=true" +
                "&createdFrom=2026-02-01T00:00:00Z" +
                "&createdTo=2026-03-01T00:00:00Z";

            // --- Rango [createdFrom, createdTo): from inclusivo, to EXCLUSIVO, combinado con
            //     búsqueda, categoría y estado.
            ProductListPage ranged = await ReadProductListAsync(client, rangeQuery);
            Assert.Equal(3, ranged.TotalCount);
            Assert.Equal(3, ranged.Items.Count);
            Assert.Equal(new[] { atFrom, insideOne, insideTwo }, ranged.Items.Select(item => item.Id).ToArray());
            Assert.DoesNotContain(ranged.Items, item =>
                item.Id == inactiveInside || item.Id == otherCategoryInside || item.Id == atTo || item.Id == afterTo);

            // --- Paginación estable con el mismo rango y filtros (orden Name, Id).
            ProductListPage firstPage = await ReadProductListAsync(
                client,
                rangeQuery.Replace("pageSize=100", "pageSize=2", StringComparison.Ordinal));
            ProductListPage secondPage = await ReadProductListAsync(
                client,
                rangeQuery
                    .Replace("pageSize=100", "pageSize=2", StringComparison.Ordinal)
                    .Replace("pageNumber=1", "pageNumber=2", StringComparison.Ordinal));

            Assert.Equal(3, firstPage.TotalCount);
            Assert.Equal(new[] { atFrom, insideOne }, firstPage.Items.Select(item => item.Id).ToArray());
            Assert.Equal(3, secondPage.TotalCount);
            Assert.Equal(new[] { insideTwo }, secondPage.Items.Select(item => item.Id).ToArray());

            // --- Rango inválido (createdFrom > createdTo): 400 con code estable.
            await AssertProblemCodeAsync(
                client,
                "/api/v1/products?pageNumber=1&pageSize=10" +
                "&createdFrom=2026-06-02T00:00:00Z&createdTo=2026-06-01T00:00:00Z",
                HttpStatusCode.BadRequest,
                "Product.InvalidDateRange");

            // --- El summary no depende del listado ni de sus filtros.
            ProductSummarySnapshot summary = await ReadSummaryAsync(client);
            Assert.Equal(7, summary.Total);
            Assert.Equal(6, summary.Active);
            Assert.Equal(1, summary.Inactive);
        }
    }

    [Fact]
    public async Task ProductList_TenantB_MustNotSeeTenantAProductsOrCounts_WithQueryFilterAndRls()
    {
        using var factory = new MsSqlWebApplicationFactory(_fixture.ConnectionString);
        var (clientA, userA, _) = await AuthenticatedClientFactory.CreateAuthenticatedClientAsync(
            factory,
            permissions: RequiredPermissions);
        var (clientB, userB, _) = await AuthenticatedClientFactory.CreateAuthenticatedClientAsync(
            factory,
            permissions: RequiredPermissions);

        using (clientA)
        using (clientB)
        {
            Guid tenantAId = userA.TenantId
                ?? throw new InvalidOperationException("El usuario de prueba A debe pertenecer a un tenant.");
            Guid tenantBId = userB.TenantId
                ?? throw new InvalidOperationException("El usuario de prueba B debe pertenecer a un tenant.");

            string suffix = Guid.NewGuid().ToString("N")[..8];
            string prefixA = $"PROTA{suffix}";
            string prefixB = $"PROTB{suffix}";

            Guid categoryA = await CreateCategoryAsync(clientA, $"{prefixA} Cat");
            Guid productA1 = await CreateProductAsync(clientA, $"{prefixA} Activo", categoryA);
            Guid productA2 = await CreateProductAsync(clientA, $"{prefixA} Inactivo", categoryA);
            await DeactivateProductAsync(clientA, productA2);

            Guid categoryB = await CreateCategoryAsync(clientB, $"{prefixB} Cat");
            Guid productB1 = await CreateProductAsync(clientB, $"{prefixB} Único", categoryB);

            DateTime insideRange = new(2026, 2, 10, 12, 0, 0, DateTimeKind.Utc);
            await SetProductCreatedAtUtcAsync(tenantAId, productA1, insideRange);
            await SetProductCreatedAtUtcAsync(tenantAId, productA2, insideRange);
            await SetProductCreatedAtUtcAsync(tenantBId, productB1, insideRange);

            const string RangeFilter =
                "&createdFrom=2026-02-01T00:00:00Z&createdTo=2026-03-01T00:00:00Z";

            // Tenant A ve exactamente sus dos productos y sus contadores reales.
            ProductListPage listA = await ReadProductListAsync(
                clientA,
                $"/api/v1/products?pageNumber=1&pageSize=100&searchTerm={Uri.EscapeDataString(prefixA)}{RangeFilter}");
            Assert.Equal(2, listA.TotalCount);
            Assert.Equal(2, listA.Items.Count);
            Assert.Contains(listA.Items, item => item.Id == productA1);
            Assert.Contains(listA.Items, item => item.Id == productA2);

            ProductSummarySnapshot summaryA = await ReadSummaryAsync(clientA);
            Assert.Equal(2, summaryA.Total);
            Assert.Equal(1, summaryA.Active);
            Assert.Equal(1, summaryA.Inactive);

            // Tenant B no ve productos de Tenant A ni por listado, búsqueda o rango.
            ProductListPage listB = await ReadProductListAsync(
                clientB,
                $"/api/v1/products?pageNumber=1&pageSize=100&searchTerm={Uri.EscapeDataString(prefixB)}{RangeFilter}");
            Assert.Equal(1, listB.TotalCount);
            ProductListItem onlyB = Assert.Single(listB.Items);
            Assert.Equal(productB1, onlyB.Id);
            Assert.Equal($"{prefixB} Único", onlyB.Name);

            ProductListPage searchAFromB = await ReadProductListAsync(
                clientB,
                $"/api/v1/products?pageNumber=1&pageSize=100&searchTerm={Uri.EscapeDataString(prefixA)}{RangeFilter}");
            Assert.Equal(0, searchAFromB.TotalCount);
            Assert.Empty(searchAFromB.Items);

            ProductSummarySnapshot summaryB = await ReadSummaryAsync(clientB);
            Assert.Equal(1, summaryB.Total);
            Assert.Equal(1, summaryB.Active);
            Assert.Equal(0, summaryB.Inactive);

            // Verificación directa contra SQL Server con contexto de Tenant B:
            // 1) EF Global Query Filter: la consulta LINQ sobre Products no devuelve filas de A.
            using var dbB = _fixture.CreateDbContext(tenantBId);
            var efProducts = await dbB.Products.AsNoTracking().ToListAsync();
            Assert.Single(efProducts);
            Assert.Equal(productB1, efProducts[0].Id);
            Assert.Equal(tenantBId, efProducts[0].TenantId);
            Assert.DoesNotContain(efProducts, product => product.TenantId == tenantAId);

            // 2) RLS en el motor: SQL crudo sin WHERE solo devuelve filas de Tenant B.
            await dbB.Database.OpenConnectionAsync();
            var connection = dbB.Database.GetDbConnection();
            var rawProducts = new List<(Guid Id, Guid TenantId, string Name)>();
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT Id, TenantId, Name FROM Products";
                using var reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    rawProducts.Add((reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2)));
                }
            }

            Assert.Contains(rawProducts, row => row.Id == productB1 && row.TenantId == tenantBId);
            Assert.All(rawProducts, row => Assert.Equal(tenantBId, row.TenantId));
            Assert.DoesNotContain(rawProducts, row => row.TenantId == tenantAId);
            Assert.DoesNotContain(rawProducts, row => row.Id == productA1 || row.Id == productA2);
        }
    }

    private sealed record ProductListItem(Guid Id, string Name, bool IsActive);

    private sealed record ProductListPage(IReadOnlyList<ProductListItem> Items, int TotalCount);

    private sealed record ProductSummarySnapshot(int Total, int Active, int Inactive);

    private static async Task<Guid> CreateCategoryAsync(HttpClient client, string name)
    {
        var response = await client.PostAsJsonAsync(
            "/api/v1/categories",
            new CreateCategoryRequest(name));
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(
            response.StatusCode == HttpStatusCode.Created,
            $"No se pudo crear la categoría '{name}': {(int)response.StatusCode} {body}");

        using var document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty("id").GetGuid();
    }

    private static async Task<Guid> CreateProductAsync(HttpClient client, string name, Guid categoryId)
    {
        var response = await client.PostAsJsonAsync(
            "/api/v1/products",
            new
            {
                name,
                priceAmount = 10.00m,
                categoryId
            });
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(
            response.StatusCode == HttpStatusCode.Created,
            $"No se pudo crear el producto '{name}': {(int)response.StatusCode} {body}");

        using var document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty("id").GetGuid();
    }

    private static async Task DeactivateProductAsync(HttpClient client, Guid id)
    {
        var response = await client.PatchAsJsonAsync(
            $"/api/v1/products/{id}/status",
            new ChangeStatusRequest(false));
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(
            response.StatusCode == HttpStatusCode.OK,
            $"No se pudo desactivar el producto '{id}': {(int)response.StatusCode} {body}");
    }

    private static async Task<ProductListPage> ReadProductListAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(
            response.StatusCode == HttpStatusCode.OK,
            $"GET {url} devolvió {(int)response.StatusCode}: {body}");

        using var document = JsonDocument.Parse(body);
        var items = document.RootElement.GetProperty("items")
            .EnumerateArray()
            .Select(item => new ProductListItem(
                item.GetProperty("id").GetGuid(),
                item.GetProperty("name").GetString()!,
                item.GetProperty("isActive").GetBoolean()))
            .ToList();

        return new ProductListPage(items, document.RootElement.GetProperty("totalCount").GetInt32());
    }

    private static async Task<ProductSummarySnapshot> ReadSummaryAsync(HttpClient client)
    {
        var response = await client.GetAsync("/api/v1/products/summary");
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(
            response.StatusCode == HttpStatusCode.OK,
            $"GET /api/v1/products/summary devolvió {(int)response.StatusCode}: {body}");

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        return new ProductSummarySnapshot(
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

    private async Task SetProductCreatedAtUtcAsync(
        Guid tenantId,
        Guid productId,
        DateTime createdAtUtc)
    {
        using var db = _fixture.CreateDbContext(tenantId);

        int updated = await db.Products
            .Where(product => product.Id == productId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(product => product.CreatedAtUtc, createdAtUtc));

        Assert.Equal(1, updated);
    }
}
