using System.Globalization;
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
/// Pruebas de integración reales contra SQL Server para el resumen agregado de Productos:
/// conteos exactos por HTTP con más productos que una página y aislamiento cross-tenant.
/// </summary>
[Collection("IntegrationTests")]
public class ProductSummarySliceIntegrationTests
{
    private static readonly string[] RequiredPermissions =
    [
        Permissions.Categories.Create,
        Permissions.Products.Create,
        Permissions.Products.Update,
        Permissions.Products.View
    ];

    private readonly MsSqlTestFixture _fixture;

    public ProductSummarySliceIntegrationTests(MsSqlTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task ProductSummary_FunctionalHttp_WithMoreThanOnePage_ReturnsExactCounts_AgainstSqlServer()
    {
        using var factory = new MsSqlWebApplicationFactory(_fixture.ConnectionString);
        var (client, _, _) = await AuthenticatedClientFactory.CreateAuthenticatedClientAsync(
            factory,
            permissions: RequiredPermissions);

        using (client)
        {
            string suffix = Guid.NewGuid().ToString("N")[..8];
            string prefix = $"PSUM{suffix}";
            Guid categoryId = await CreateCategoryAsync(client, $"{prefix} Categoría");
            const int totalProducts = 25;
            const int inactiveProducts = 4;

            var productIds = new List<Guid>(totalProducts);
            for (int i = 1; i <= totalProducts; i++)
            {
                Guid id = await CreateProductAsync(client, $"{prefix} Producto {i:D2}", categoryId);
                productIds.Add(id);
            }

            foreach (Guid id in productIds.Take(inactiveProducts))
            {
                await DeactivateProductAsync(client, id);
            }

            // El listado usa una página de 10 y devuelve totalCount=25; el summary no depende de la página.
            ProductPage page = await ReadPageAsync(
                client,
                $"/api/v1/products?pageNumber=1&pageSize=10&searchTerm={Uri.EscapeDataString(prefix)}");
            Assert.Equal(totalProducts, page.TotalCount);
            Assert.Equal(10, page.ItemCount);
            Assert.True(page.TotalCount > page.ItemCount);

            // Un listado filtrado (búsqueda + estado inactivo + pageSize=5) tampoco altera el summary.
            ProductPage filteredPage = await ReadPageAsync(
                client,
                $"/api/v1/products?pageNumber=1&pageSize=5&isActive=false" +
                $"&searchTerm={Uri.EscapeDataString(prefix)}");
            Assert.Equal(inactiveProducts, filteredPage.TotalCount);
            Assert.Equal(inactiveProducts, filteredPage.ItemCount);

            ProductSummarySnapshot summary = await ReadSummaryAsync(client);
            Assert.Equal(totalProducts, summary.Total);
            Assert.Equal(totalProducts - inactiveProducts, summary.Active);
            Assert.Equal(inactiveProducts, summary.Inactive);
            Assert.Equal(summary.Total, summary.Active + summary.Inactive);
        }
    }

    [Fact]
    public async Task ProductSummary_CrossTenant_TenantB_DoesNotCountTenantAProducts_AgainstSqlServer()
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

            Guid categoryA = await CreateCategoryAsync(clientA, $"PSUMA{suffix}");
            var productIdsA = new List<Guid>();
            for (int i = 1; i <= 5; i++)
            {
                productIdsA.Add(await CreateProductAsync(clientA, $"PSUMA{suffix} Producto {i}", categoryA));
            }

            // Tenant A: 5 productos, 2 inactivos.
            await DeactivateProductAsync(clientA, productIdsA[0]);
            await DeactivateProductAsync(clientA, productIdsA[1]);

            Guid categoryB = await CreateCategoryAsync(clientB, $"PSUMB{suffix}");
            Guid productB1 = await CreateProductAsync(clientB, $"PSUMB{suffix} Producto 1", categoryB);
            _ = await CreateProductAsync(clientB, $"PSUMB{suffix} Producto 2", categoryB);
            await DeactivateProductAsync(clientB, productB1);

            ProductSummarySnapshot summaryA = await ReadSummaryAsync(clientA);
            Assert.Equal(5, summaryA.Total);
            Assert.Equal(3, summaryA.Active);
            Assert.Equal(2, summaryA.Inactive);

            // Tenant B solo cuenta sus 2 productos (1 activo, 1 inactivo), nunca los 5 de A.
            ProductSummarySnapshot summaryB = await ReadSummaryAsync(clientB);
            Assert.Equal(2, summaryB.Total);
            Assert.Equal(1, summaryB.Active);
            Assert.Equal(1, summaryB.Inactive);
            Assert.NotEqual(summaryA.Total, summaryB.Total);

            // Verificación directa contra SQL Server en contexto de Tenant B:
            // Global Query Filter y RLS solo exponen los productos de B.
            using var dbB = _fixture.CreateDbContext(tenantBId);
            Assert.Equal(2, await dbB.Products.CountAsync());
            Assert.Equal(0, await dbB.Products.CountAsync(p => p.TenantId == tenantAId));

            await dbB.Database.OpenConnectionAsync();
            var connection = dbB.Database.GetDbConnection();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM Products";
            int rawCount = Convert.ToInt32(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
            Assert.Equal(2, rawCount);
        }
    }

    private sealed record ProductSummarySnapshot(int Total, int Active, int Inactive);

    private sealed record ProductPage(int TotalCount, int ItemCount);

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

    private static async Task<ProductPage> ReadPageAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(
            response.StatusCode == HttpStatusCode.OK,
            $"GET {url} devolvió {(int)response.StatusCode}: {body}");

        using var document = JsonDocument.Parse(body);
        return new ProductPage(
            document.RootElement.GetProperty("totalCount").GetInt32(),
            document.RootElement.GetProperty("items").GetArrayLength());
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
}
