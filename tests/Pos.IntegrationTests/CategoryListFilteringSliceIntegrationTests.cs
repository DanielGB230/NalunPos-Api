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
/// Pruebas de integración reales contra SQL Server para el listado y el resumen de Categorías:
/// filtros de servidor (búsqueda escapada, estado, rango [from, to)), paginación estable,
/// códigos de error estables, contadores agregados y aislamiento cross-tenant. Sin mocks.
/// </summary>
[Collection("IntegrationTests")]
public class CategoryListFilteringSliceIntegrationTests
{
    private readonly MsSqlTestFixture _fixture;

    public CategoryListFilteringSliceIntegrationTests(MsSqlTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task CategoryListAndSummary_FilterBySearchStatusDateRangeAndPaginate_AgainstSqlServer()
    {
        using var factory = new MsSqlWebApplicationFactory(_fixture.ConnectionString);
        var (client, user, _) = await AuthenticatedClientFactory.CreateAuthenticatedClientAsync(
            factory,
            permissions:
            [
                Permissions.Categories.View,
                Permissions.Categories.Create,
                Permissions.Categories.Update
            ]);

        using (client)
        {
            Guid tenantId = user.TenantId ?? throw new InvalidOperationException("El usuario de prueba debe pertenecer a un tenant.");
            string suffix = Guid.NewGuid().ToString("N")[..8];
            string prefix = $"CAT{suffix}";

            // 8 categorías creadas en el mes UTC en curso: 3 activas base + 1 inactiva + 4 de
            // búsqueda literal (dos con comodín real y dos trampas con X).
            await CreateCategoryAsync(client, $"{prefix} Alfa", "Descripción Alfa");
            await CreateCategoryAsync(client, $"{prefix} Beta", null);
            await CreateCategoryAsync(client, $"{prefix} Gamma", "Descripción Gamma");
            Guid inactiveId = await CreateCategoryAsync(client, $"{prefix} Delta Inactiva", null);
            await DeactivateCategoryAsync(client, inactiveId);

            Guid percentLiteralId = await CreateCategoryAsync(client, $"{prefix} Cien% Cobre", null);
            await CreateCategoryAsync(client, $"{prefix} CienX Cobre", null);
            Guid underscoreLiteralId = await CreateCategoryAsync(client, $"{prefix} Guion_Jo", null);
            await CreateCategoryAsync(client, $"{prefix} GuionXJo", null);

            // 5 categorías con la misma fecha para probar paginación estable y orden determinista.
            var paginationIds = new List<Guid>();
            for (int i = 1; i <= 5; i++)
            {
                Guid id = await CreateCategoryAsync(
                    client,
                    $"{prefix} Pag {i.ToString("D2", CultureInfo.InvariantCulture)}",
                    null);
                paginationIds.Add(id);
            }

            // 3 categorías en los bordes del rango [from, to): inicio incluido, interior incluido
            // y límite superior EXCLUSIVO.
            DateTime from = new(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc);
            DateTime to = new(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);
            DateTime middle = new(2026, 2, 15, 12, 0, 0, DateTimeKind.Utc);

            Guid atLowerBoundId = await CreateCategoryAsync(client, $"{prefix} Borde Inicio", null);
            Guid insideId = await CreateCategoryAsync(client, $"{prefix} Borde Medio", null);
            Guid atUpperBoundId = await CreateCategoryAsync(client, $"{prefix} Borde Fin", null);
            Guid afterUpperBoundId = await CreateCategoryAsync(client, $"{prefix} Borde Después", null);

            foreach (Guid id in paginationIds)
            {
                await SetCategoryCreatedAtUtcAsync(tenantId, id, middle);
            }
            await SetCategoryCreatedAtUtcAsync(tenantId, atLowerBoundId, from);
            await SetCategoryCreatedAtUtcAsync(tenantId, insideId, middle);
            await SetCategoryCreatedAtUtcAsync(tenantId, atUpperBoundId, to);
            await SetCategoryCreatedAtUtcAsync(tenantId, afterUpperBoundId, to.AddDays(1));

            // --- Filtro por estado: solo ese estado y totalCount correcto.
            string baseUrl = $"/api/v1/categories?pageNumber=1&pageSize=100" +
                             $"&searchTerm={Uri.EscapeDataString(prefix)}";

            var activeFilter = await ReadListAsync(client, $"{baseUrl}&isActive=true");
            Assert.Equal(16, activeFilter.TotalCount);
            Assert.Equal(16, activeFilter.Items.Count);
            Assert.All(activeFilter.Items, item => Assert.True(item.IsActive));

            var inactiveFilter = await ReadListAsync(client, $"{baseUrl}&isActive=false");
            Assert.Equal(1, inactiveFilter.TotalCount);
            CategoryListItem onlyInactive = Assert.Single(inactiveFilter.Items);
            Assert.Equal(inactiveId, onlyInactive.Id);
            Assert.False(onlyInactive.IsActive);

            // --- % y _ se buscan literalmente (si no, devolverían 2 coincidencias cada uno).
            var percentSearch = await ReadListAsync(
                client,
                $"/api/v1/categories?pageNumber=1&pageSize=100" +
                $"&searchTerm={Uri.EscapeDataString($"{prefix} Cien%")}");
            Assert.Equal(1, percentSearch.TotalCount);
            CategoryListItem onlyPercent = Assert.Single(percentSearch.Items);
            Assert.Equal(percentLiteralId, onlyPercent.Id);

            var underscoreSearch = await ReadListAsync(
                client,
                $"/api/v1/categories?pageNumber=1&pageSize=100" +
                $"&searchTerm={Uri.EscapeDataString($"{prefix} Guion_Jo")}");
            Assert.Equal(1, underscoreSearch.TotalCount);
            CategoryListItem onlyUnderscore = Assert.Single(underscoreSearch.Items);
            Assert.Equal(underscoreLiteralId, onlyUnderscore.Id);

            // --- Rango [from, to): inicio inclusivo, límite superior EXCLUSIVO.
            var rangeFilter = await ReadListAsync(
                client,
                $"/api/v1/categories?pageNumber=1&pageSize=100" +
                $"&searchTerm={Uri.EscapeDataString(prefix)}" +
                "&createdFrom=2026-02-01T00:00:00Z" +
                "&createdTo=2026-03-01T00:00:00Z&isActive=true");
            Assert.Equal(7, rangeFilter.TotalCount);
            Assert.Equal(7, rangeFilter.Items.Count);
            Assert.Contains(rangeFilter.Items, item => item.Id == atLowerBoundId);
            Assert.Contains(rangeFilter.Items, item => item.Id == insideId);
            Assert.DoesNotContain(rangeFilter.Items, item => item.Id == atUpperBoundId);
            Assert.DoesNotContain(rangeFilter.Items, item => item.Id == afterUpperBoundId);
            Assert.All(
                paginationIds,
                id => Assert.Contains(rangeFilter.Items, item => item.Id == id));

            // --- Paginación estable con orden determinista (Name, Id): sin repetir ni saltar filas.
            var pageOne = await ReadListAsync(
                client,
                $"/api/v1/categories?pageNumber=1&pageSize=2" +
                $"&searchTerm={Uri.EscapeDataString($"{prefix} Pag")}");
            var pageTwo = await ReadListAsync(
                client,
                $"/api/v1/categories?pageNumber=2&pageSize=2" +
                $"&searchTerm={Uri.EscapeDataString($"{prefix} Pag")}");
            var pageThree = await ReadListAsync(
                client,
                $"/api/v1/categories?pageNumber=3&pageSize=2" +
                $"&searchTerm={Uri.EscapeDataString($"{prefix} Pag")}");
            var allPages = await ReadListAsync(
                client,
                $"/api/v1/categories?pageNumber=1&pageSize=100" +
                $"&searchTerm={Uri.EscapeDataString($"{prefix} Pag")}");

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

            var actualPagedNames = pageOne.Items.Select(i => i.Name)
                .Concat(pageTwo.Items.Select(i => i.Name))
                .Concat(pageThree.Items.Select(i => i.Name))
                .ToList();
            var expectedNames = await ReadDatabaseCategoryNamesOrderedAsync(tenantId, $"{prefix} Pag");
            Assert.Equal(expectedNames, actualPagedNames);
            Assert.Equal(expectedNames, allPages.Items.Select(i => i.Name).ToList());

            // --- Valores inválidos: 400 con code estable.
            await AssertProblemCodeAsync(
                client,
                $"/api/v1/categories?pageNumber=1&pageSize=0&searchTerm={Uri.EscapeDataString(prefix)}",
                HttpStatusCode.BadRequest,
                "Category.PageSizeOutOfRange");
            await AssertProblemCodeAsync(
                client,
                $"/api/v1/categories?pageNumber=1&pageSize=101&searchTerm={Uri.EscapeDataString(prefix)}",
                HttpStatusCode.BadRequest,
                "Category.PageSizeOutOfRange");
            await AssertProblemCodeAsync(
                client,
                "/api/v1/categories?pageNumber=1&pageSize=10" +
                "&createdFrom=2026-06-02T00:00:00Z&createdTo=2026-06-01T00:00:00Z",
                HttpStatusCode.BadRequest,
                "Category.InvalidDateRange");

            // --- Summary: una consulta agrupada que coincide con los conteos exactos.
            var summaryResponse = await client.GetAsync("/api/v1/categories/summary");
            string summaryBody = await summaryResponse.Content.ReadAsStringAsync();
            Assert.True(
                summaryResponse.StatusCode == HttpStatusCode.OK,
                $"GET /api/v1/categories/summary devolvió {(int)summaryResponse.StatusCode}: {summaryBody}");
            using var summaryDocument = JsonDocument.Parse(summaryBody);
            var summary = summaryDocument.RootElement;

            Assert.Equal(17, summary.GetProperty("total").GetInt32());
            Assert.Equal(16, summary.GetProperty("active").GetInt32());
            Assert.Equal(1, summary.GetProperty("inactive").GetInt32());
            Assert.Equal(8, summary.GetProperty("createdThisMonth").GetInt32());
            Assert.Equal(
                summary.GetProperty("total").GetInt32(),
                summary.GetProperty("active").GetInt32() + summary.GetProperty("inactive").GetInt32());
        }
    }

    [Fact]
    public async Task CategoryListAndSummary_TenantB_MustNotSeeTenantACategoriesOrCounts_WithQueryFilterAndRls()
    {
        using var factory = new MsSqlWebApplicationFactory(_fixture.ConnectionString);
        var permissions = new[]
        {
            Permissions.Categories.View,
            Permissions.Categories.Create,
            Permissions.Categories.Update
        };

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

            Guid categoryA1 = await CreateCategoryAsync(clientA, $"{prefixA} Activa", null);
            Guid categoryA2 = await CreateCategoryAsync(clientA, $"{prefixA} Inactiva", null);
            await DeactivateCategoryAsync(clientA, categoryA2);
            Guid categoryB1 = await CreateCategoryAsync(clientB, $"{prefixB} Única", null);

            // Tenant A ve exactamente sus dos categorías y sus contadores reales.
            var listA = await ReadListAsync(clientA, "/api/v1/categories?pageNumber=1&pageSize=100");
            Assert.Equal(2, listA.TotalCount);
            Assert.Equal(2, listA.Items.Count);
            Assert.Contains(listA.Items, item => item.Id == categoryA1);
            Assert.Contains(listA.Items, item => item.Id == categoryA2);
            Assert.Equal(1, await ReadSummaryTotalAsync(clientA, "active"));
            Assert.Equal(1, await ReadSummaryTotalAsync(clientA, "inactive"));

            // Tenant B no ve categorías de Tenant A ni por listado ni por búsqueda.
            var listB = await ReadListAsync(clientB, "/api/v1/categories?pageNumber=1&pageSize=100");
            Assert.Equal(1, listB.TotalCount);
            CategoryListItem onlyB = Assert.Single(listB.Items);
            Assert.Equal(categoryB1, onlyB.Id);
            Assert.DoesNotContain(listB.Items, item => item.Id == categoryA1 || item.Id == categoryA2);

            var searchAFromB = await ReadListAsync(
                clientB,
                $"/api/v1/categories?pageNumber=1&pageSize=100&searchTerm={Uri.EscapeDataString(prefixA)}");
            Assert.Equal(0, searchAFromB.TotalCount);
            Assert.Empty(searchAFromB.Items);

            // El summary de Tenant B solo agrega sus filas (si hubiera fuga serían 3, no 1).
            var summaryBResponse = await clientB.GetAsync("/api/v1/categories/summary");
            string summaryBBody = await summaryBResponse.Content.ReadAsStringAsync();
            Assert.True(
                summaryBResponse.StatusCode == HttpStatusCode.OK,
                $"GET /api/v1/categories/summary (Tenant B) devolvió {(int)summaryBResponse.StatusCode}: {summaryBBody}");
            using var summaryBDocument = JsonDocument.Parse(summaryBBody);
            var summaryB = summaryBDocument.RootElement;
            Assert.Equal(1, summaryB.GetProperty("total").GetInt32());
            Assert.Equal(1, summaryB.GetProperty("active").GetInt32());
            Assert.Equal(0, summaryB.GetProperty("inactive").GetInt32());

            // Verificación directa contra SQL Server con contexto de Tenant B:
            // 1) EF Global Query Filter: la consulta LINQ sobre Categories no devuelve filas de A.
            using var dbB = _fixture.CreateDbContext(tenantBId);
            var efCategories = await dbB.Categories.AsNoTracking().ToListAsync();
            Assert.Single(efCategories);
            var efB = efCategories[0];
            Assert.Equal(categoryB1, efB.Id);
            Assert.Equal(tenantBId, efB.TenantId);
            Assert.All(efCategories, c => Assert.Equal(tenantBId, c.TenantId));
            Assert.DoesNotContain(efCategories, c => c.Id == categoryA1 || c.Id == categoryA2);

            // 2) RLS en el motor: SQL crudo sin WHERE solo devuelve filas de Tenant B.
            await dbB.Database.OpenConnectionAsync();
            var connection = dbB.Database.GetDbConnection();
            var rawCategories = new List<(Guid Id, Guid TenantId, string Name)>();
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT Id, TenantId, Name FROM Categories";
                using var reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    rawCategories.Add((reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2)));
                }
            }

            Assert.Contains(rawCategories, row => row.Id == categoryB1 && row.TenantId == tenantBId);
            Assert.All(rawCategories, row => Assert.Equal(tenantBId, row.TenantId));
            Assert.DoesNotContain(rawCategories, row => row.TenantId == tenantAId);
            Assert.DoesNotContain(rawCategories, row => row.Id == categoryA1 || row.Id == categoryA2);
        }
    }

    private sealed record CategoryListItem(Guid Id, string Name, bool IsActive);

    private sealed record CategoryListPage(IReadOnlyList<CategoryListItem> Items, int TotalCount);

    private static async Task<Guid> CreateCategoryAsync(HttpClient client, string name, string? description)
    {
        var response = await client.PostAsJsonAsync(
            "/api/v1/categories",
            new CreateCategoryRequest(name, description));
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(
            response.StatusCode == HttpStatusCode.Created,
            $"No se pudo crear la categoría '{name}': {(int)response.StatusCode} {body}");

        using var document = JsonDocument.Parse(body);
        Guid id = document.RootElement.GetProperty("id").GetGuid();
        Assert.NotEqual(Guid.Empty, id);
        return id;
    }

    private static async Task DeactivateCategoryAsync(HttpClient client, Guid id)
    {
        var response = await client.PatchAsJsonAsync(
            $"/api/v1/categories/{id}/status",
            new ChangeStatusRequest(false));
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(
            response.StatusCode == HttpStatusCode.OK,
            $"No se pudo desactivar la categoría '{id}': {(int)response.StatusCode} {body}");
    }

    private static async Task<CategoryListPage> ReadListAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(
            response.StatusCode == HttpStatusCode.OK,
            $"GET {url} devolvió {(int)response.StatusCode}: {body}");

        using var document = JsonDocument.Parse(body);
        var items = document.RootElement.GetProperty("items")
            .EnumerateArray()
            .Select(item => new CategoryListItem(
                item.GetProperty("id").GetGuid(),
                item.GetProperty("name").GetString()!,
                item.GetProperty("isActive").GetBoolean()))
            .ToList();

        return new CategoryListPage(items, document.RootElement.GetProperty("totalCount").GetInt32());
    }

    private static async Task<int> ReadSummaryTotalAsync(HttpClient client, string metric)
    {
        var response = await client.GetAsync("/api/v1/categories/summary");
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(
            response.StatusCode == HttpStatusCode.OK,
            $"GET /api/v1/categories/summary devolvió {(int)response.StatusCode}: {body}");

        using var document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty(metric).GetInt32();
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

    private async Task SetCategoryCreatedAtUtcAsync(
        Guid tenantId,
        Guid categoryId,
        DateTime createdAtUtc)
    {
        using var db = _fixture.CreateDbContext(tenantId);

        int updated = await db.Categories
            .Where(c => c.Id == categoryId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(c => c.CreatedAtUtc, createdAtUtc));

        Assert.Equal(1, updated);
    }

    private async Task<IReadOnlyList<string>> ReadDatabaseCategoryNamesOrderedAsync(
        Guid tenantId,
        string namePrefix)
    {
        using var db = _fixture.CreateDbContext(tenantId);

        return await db.Categories
            .AsNoTracking()
            .Where(c => c.Name.StartsWith(namePrefix))
            .OrderBy(c => c.Name)
            .ThenBy(c => c.Id)
            .Select(c => c.Name)
            .ToListAsync();
    }
}
