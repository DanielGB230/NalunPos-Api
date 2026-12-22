using System.Globalization;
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
/// Pruebas de integración reales contra SQL Server para SLICE T2-B:
/// filtros de estado, búsqueda escapada, orden determinista, paginación estable y
/// resumen agregado del listado de Tenants. Sin mocks de persistencia.
/// </summary>
[Collection("IntegrationTests")]
public class TenantListFilteringSliceIntegrationTests
{
    private static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly MsSqlTestFixture _fixture;

    public TenantListFilteringSliceIntegrationTests(MsSqlTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task TenantListAndSummary_FilterByStatusSearchOrderAndPaginate_AgainstSqlServer()
    {
        // Arrange: API real sobre SQL Server con SuperAdmin sembrado.
        using var factory = new MsSqlWebApplicationFactory(_fixture.ConnectionString);
        string superAdminToken = await CreateSuperAdminTokenAsync(factory);
        using var client = CreateClient(factory, superAdminToken);

        string suffix = Guid.NewGuid().ToString("N")[..8];
        string prefix = $"T2B{suffix}";

        DateTime paginationDate = new(2026, 3, 15, 12, 0, 0, DateTimeKind.Utc);

        // 1. Tres estados con nombres/RUC distintos.
        Guid activeAId = await CreateTenantAsync(client, $"{prefix} Alfa Activa", NewTaxId(), suffix, "active_a");
        Guid activeBId = await CreateTenantAsync(client, $"{prefix} Beta Activa", NewTaxId(), suffix, "active_b");
        await ActivateAsync(client, activeAId);
        await ActivateAsync(client, activeBId);

        Guid pendingId = await CreateTenantAsync(client, $"{prefix} Gamma Pendiente", NewTaxId(), suffix, "pending");
        Guid suspendedId = await CreateTenantAsync(client, $"{prefix} Delta Suspendida", NewTaxId(), suffix, "suspended");
        await ActivateAsync(client, suspendedId);
        await SuspendAsync(client, suspendedId);

        // 2. Caracteres LIKE literales: % y _ no deben funcionar como comodines.
        string percentTaxId = NewTaxId();
        Guid percentLiteralId = await CreateTenantAsync(
            client, $"{prefix} Cien% Cobre", percentTaxId, suffix, "percent_literal");
        await CreateTenantAsync(client, $"{prefix} CienX Cobre", NewTaxId(), suffix, "percent_wildcard");

        Guid underscoreLiteralId = await CreateTenantAsync(
            client, $"{prefix} Guion_Jo", NewTaxId(), suffix, "underscore_literal");
        await CreateTenantAsync(client, $"{prefix} GuionXJo", NewTaxId(), suffix, "underscore_wildcard");

        // 3. Cinco filas con la MISMA fecha para probar paginación estable por Id.
        var paginationIds = new List<Guid>();
        for (int i = 1; i <= 5; i++)
        {
            Guid id = await CreateTenantAsync(
                client, $"{prefix} Pag {i.ToString("D2", CultureInfo.InvariantCulture)}", NewTaxId(), suffix, $"page_{i}");
            paginationIds.Add(id);
        }
        foreach (Guid id in paginationIds)
        {
            await SetCreatedAtUtcAsync(factory, id, paginationDate);
        }

        // --- Filtro por estado: el servidor devuelve solo ese estado y totalCount correcto.
        var activeFilter = await ReadListAsync(
            client,
            $"/api/v1/platform/tenants?pageNumber=1&pageSize=100" +
            $"&searchTerm={Uri.EscapeDataString(prefix)}&status=Active");
        Assert.Equal(2, activeFilter.TotalCount);
        Assert.All(activeFilter.Items, item => Assert.Equal("Active", item.Status));
        Assert.Contains(activeFilter.Items, item => item.Id == activeAId);
        Assert.Contains(activeFilter.Items, item => item.Id == activeBId);

        var pendingFilter = await ReadListAsync(
            client,
            $"/api/v1/platform/tenants?pageNumber=1&pageSize=100" +
            $"&searchTerm={Uri.EscapeDataString(prefix)}&status=PendingProvisioning");
        Assert.Equal(
            await CountSeededByStatusAsync(factory, prefix, Pos.Domain.Enums.TenantStatus.PendingProvisioning),
            pendingFilter.TotalCount);
        Assert.Contains(pendingFilter.Items, item => item.Id == pendingId);

        var suspendedFilter = await ReadListAsync(
            client,
            $"/api/v1/platform/tenants?pageNumber=1&pageSize=100" +
            $"&searchTerm={Uri.EscapeDataString(prefix)}&status=Suspended");
        Assert.Equal(1, suspendedFilter.TotalCount);
        Assert.Single(suspendedFilter.Items);
        Assert.Equal(suspendedId, suspendedFilter.Items[0].Id);

        // --- Paginación estable con la misma fecha: sin repetir ni saltar filas.
        var pageOne = await ReadListAsync(
            client,
            $"/api/v1/platform/tenants?pageNumber=1&pageSize=2" +
            $"&searchTerm={Uri.EscapeDataString($"{prefix} Pag")}&sort=CreatedDesc");
        var pageTwo = await ReadListAsync(
            client,
            $"/api/v1/platform/tenants?pageNumber=2&pageSize=2" +
            $"&searchTerm={Uri.EscapeDataString($"{prefix} Pag")}&sort=CreatedDesc");
        var pageThree = await ReadListAsync(
            client,
            $"/api/v1/platform/tenants?pageNumber=3&pageSize=2" +
            $"&searchTerm={Uri.EscapeDataString($"{prefix} Pag")}&sort=CreatedDesc");

        Assert.Equal(5, pageOne.TotalCount);
        var pagedIds = pageOne.Items.Select(i => i.Id)
            .Concat(pageTwo.Items.Select(i => i.Id))
            .Concat(pageThree.Items.Select(i => i.Id))
            .ToList();
        Assert.Equal(5, pagedIds.Count);
        Assert.Equal(5, pagedIds.Distinct().Count());
        Assert.Equal(paginationIds.OrderBy(id => id), pagedIds.OrderBy(id => id));

        // --- Búsqueda por nombre y por RUC.
        var byName = await ReadListAsync(
            client,
            $"/api/v1/platform/tenants?pageNumber=1&pageSize=100" +
            $"&searchTerm={Uri.EscapeDataString($"{prefix} Pag 03")}");
        Assert.Equal(1, byName.TotalCount);
        Assert.Equal($"{prefix} Pag 03", byName.Items[0].Name);

        var byTaxId = await ReadListAsync(
            client,
            $"/api/v1/platform/tenants?pageNumber=1&pageSize=100" +
            $"&searchTerm={Uri.EscapeDataString(percentTaxId)}");
        Assert.Equal(1, byTaxId.TotalCount);
        Assert.Equal(percentLiteralId, byTaxId.Items[0].Id);
        Assert.Equal(percentTaxId, byTaxId.Items[0].DocumentNumber);

        // --- % y _ se buscan literalmente (si no, devolverían 2 coincidencias cada uno).
        var percentSearch = await ReadListAsync(
            client,
            $"/api/v1/platform/tenants?pageNumber=1&pageSize=100" +
            $"&searchTerm={Uri.EscapeDataString($"{prefix} Cien%")}");
        Assert.Equal(1, percentSearch.TotalCount);
        Assert.Equal(percentLiteralId, percentSearch.Items[0].Id);

        var underscoreSearch = await ReadListAsync(
            client,
            $"/api/v1/platform/tenants?pageNumber=1&pageSize=100" +
            $"&searchTerm={Uri.EscapeDataString($"{prefix} Guion_Jo")}");
        Assert.Equal(1, underscoreSearch.TotalCount);
        Assert.Equal(underscoreLiteralId, underscoreSearch.Items[0].Id);

        // --- Orden: Desc, Asc y Nombre, siempre sobre el mismo conjunto filtrado.
        string orderedUrlBase =
            $"/api/v1/platform/tenants?pageNumber=1&pageSize=100&searchTerm={Uri.EscapeDataString(prefix)}";

        var createdDesc = await ReadListAsync(client, $"{orderedUrlBase}&sort=CreatedDesc");
        Assert.Equal(createdDesc.TotalCount, createdDesc.Items.Count);
        Assert.True(
            IsNonIncreasing(createdDesc.Items.Select(i => i.CreatedAtUtc)),
            "CreatedDesc debe devolver fechas no crecientes.");

        var createdAsc = await ReadListAsync(client, $"{orderedUrlBase}&sort=CreatedAsc");
        Assert.True(
            IsNonDecreasing(createdAsc.Items.Select(i => i.CreatedAtUtc)),
            "CreatedAsc debe devolver fechas no decrecientes.");

        var nameAsc = await ReadListAsync(client, $"{orderedUrlBase}&sort=NameAsc");
        // La comparación de nombres la define la colación de SQL Server (por ejemplo
        // Guion_Jo < GuionXJo), no StringComparer.OrdinalIgnoreCase de .NET. Se compara
        // contra el mismo ORDER BY ejecutado por la base para no atar la prueba a una
        // colación concreta.
        var actualNames = nameAsc.Items.Select(i => i.Name).ToList();
        var expectedNames = await ReadDatabaseNamesOrderedAsync(factory, prefix);
        Assert.Equal(expectedNames, actualNames);
        Assert.Equal(new HashSet<Guid>(nameAsc.Items.Select(i => i.Id)).Count, nameAsc.Items.Count);

        // --- Valores inválidos: 400 con code estable.
        await AssertProblemCodeAsync(
            client, "/api/v1/platform/tenants?status=Tesorería", HttpStatusCode.BadRequest,
            "Tenant.StatusInvalid");
        await AssertProblemCodeAsync(
            client, "/api/v1/platform/tenants?status=99", HttpStatusCode.BadRequest,
            "Tenant.StatusInvalid");
        await AssertProblemCodeAsync(
            client, "/api/v1/platform/tenants?sort=NoExiste", HttpStatusCode.BadRequest,
            "Tenant.SortInvalid");
        await AssertProblemCodeAsync(
            client, "/api/v1/platform/tenants?sort=99", HttpStatusCode.BadRequest,
            "Tenant.SortInvalid");
        await AssertProblemCodeAsync(
            client,
            "/api/v1/platform/tenants?createdFrom=2026-06-02T00:00:00Z&createdTo=2026-06-01T00:00:00Z",
            HttpStatusCode.BadRequest,
            "Tenant.InvalidDateRange");

        // --- Summary: una consulta agrupada que coincide con la base real.
        var summaryResponse = await client.GetAsync("/api/v1/platform/tenants/summary");
        Assert.Equal(HttpStatusCode.OK, summaryResponse.StatusCode);
        using var summaryDocument = JsonDocument.Parse(await summaryResponse.Content.ReadAsStringAsync());
        var summary = summaryDocument.RootElement;

        var expected = await ReadDatabaseSummaryAsync(factory);
        Assert.Equal(expected.Total, summary.GetProperty("total").GetInt32());
        Assert.Equal(expected.Active, summary.GetProperty("active").GetInt32());
        Assert.Equal(
            expected.PendingProvisioning,
            summary.GetProperty("pendingProvisioning").GetInt32());
        Assert.Equal(expected.Suspended, summary.GetProperty("suspended").GetInt32());
        Assert.Equal(
            expected.CreatedThisMonth,
            summary.GetProperty("createdThisMonth").GetInt32());
        Assert.Equal(
            summary.GetProperty("total").GetInt32(),
            summary.GetProperty("active").GetInt32() +
            summary.GetProperty("pendingProvisioning").GetInt32() +
            summary.GetProperty("suspended").GetInt32());
    }

    [Fact]
    public async Task TenantListAndSummary_TenantAdminReceives403()
    {
        // Arrange: tenant real activo y su TenantAdmin (rol de tenant, sin rol SuperAdmin).
        using var factory = new MsSqlWebApplicationFactory(_fixture.ConnectionString);
        string superAdminToken = await CreateSuperAdminTokenAsync(factory);
        using var superAdminClient = CreateClient(factory, superAdminToken);

        string suffix = Guid.NewGuid().ToString("N")[..8];
        string adminEmail = $"admin_t2b_{suffix}@tenant.test";
        const string adminPassword = "SliceT2BSecurity2026!Secure";

        var createResponse = await superAdminClient.PostAsJsonAsync(
            "/api/v1/platform/tenants",
            new CreateTenantRequest(
                $"Empresa T2B Seguridad {suffix}",
                NewTaxId(),
                "USD",
                adminEmail,
                adminPassword));
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        Guid tenantId = await createResponse.Content.ReadFromJsonAsync<Guid>(s_jsonOptions);

        var activateResponse = await superAdminClient.PatchAsJsonAsync(
            $"/api/v1/platform/tenants/{tenantId}/status",
            new ChangeStatusRequest(true));
        Assert.Equal(HttpStatusCode.OK, activateResponse.StatusCode);

        string tenantAdminToken = await LoginAsync(factory, adminEmail, adminPassword);
        using var tenantAdminClient = CreateClient(factory, tenantAdminToken);

        // Act + Assert: 403 tanto en el listado como en el resumen de plataforma.
        var listResponse = await tenantAdminClient.GetAsync(
            "/api/v1/platform/tenants?pageNumber=1&pageSize=10&status=Active&sort=NameAsc");
        Assert.Equal(HttpStatusCode.Forbidden, listResponse.StatusCode);

        var summaryResponse = await tenantAdminClient.GetAsync("/api/v1/platform/tenants/summary");
        Assert.Equal(HttpStatusCode.Forbidden, summaryResponse.StatusCode);
    }

    private sealed record TenantListItem(
        Guid Id,
        string Name,
        string DocumentNumber,
        string Status,
        DateTime CreatedAtUtc);

    private sealed record TenantListPage(IReadOnlyList<TenantListItem> Items, int TotalCount);

    private static async Task<TenantListPage> ReadListAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(
            response.StatusCode == HttpStatusCode.OK,
            $"GET {url} devolvió {(int)response.StatusCode}: {body}");

        using var document = JsonDocument.Parse(body);
        var items = document.RootElement.GetProperty("items")
            .EnumerateArray()
            .Select(item => new TenantListItem(
                item.GetProperty("id").GetGuid(),
                item.GetProperty("name").GetString()!,
                item.GetProperty("documentNumber").GetString()!,
                item.GetProperty("status").GetString()!,
                item.GetProperty("createdAtUtc").GetDateTime()))
            .ToList();

        return new TenantListPage(items, document.RootElement.GetProperty("totalCount").GetInt32());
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

    private static bool IsNonIncreasing(IEnumerable<DateTime> values)
    {
        DateTime? previous = null;
        foreach (DateTime value in values)
        {
            if (previous.HasValue && value > previous.Value) return false;
            previous = value;
        }
        return true;
    }

    private static bool IsNonDecreasing(IEnumerable<DateTime> values)
    {
        DateTime? previous = null;
        foreach (DateTime value in values)
        {
            if (previous.HasValue && value < previous.Value) return false;
            previous = value;
        }
        return true;
    }

    private static string NewTaxId()
    {
        return $"20{Random.Shared.NextInt64(0, 1_000_000_000):D9}";
    }

    private static async Task<Guid> CreateTenantAsync(
        HttpClient client,
        string name,
        string taxId,
        string suffix,
        string label)
    {
        var response = await client.PostAsJsonAsync(
            "/api/v1/platform/tenants",
            new CreateTenantRequest(
                name,
                taxId,
                "USD",
                $"t2b_{label}_{suffix}@tenant.test",
                "SliceT2BPass2026!Secure"));

        string body = await response.Content.ReadAsStringAsync();
        Assert.True(
            response.StatusCode == HttpStatusCode.Created,
            $"No se pudo crear el tenant '{name}': {body}");

        Guid id = await response.Content.ReadFromJsonAsync<Guid>(s_jsonOptions);
        Assert.NotEqual(Guid.Empty, id);
        return id;
    }

    private static async Task ActivateAsync(HttpClient client, Guid tenantId)
    {
        var response = await client.PatchAsJsonAsync(
            $"/api/v1/platform/tenants/{tenantId}/status",
            new ChangeStatusRequest(true));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task SuspendAsync(HttpClient client, Guid tenantId)
    {
        var response = await client.PatchAsJsonAsync(
            $"/api/v1/platform/tenants/{tenantId}/status",
            new ChangeStatusRequest(false));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task SetCreatedAtUtcAsync(
        MsSqlWebApplicationFactory factory,
        Guid tenantId,
        DateTime createdAtUtc)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantSetter>().SetSuperAdmin(true);
        var db = scope.ServiceProvider.GetRequiredService<PosDbContext>();

        int updated = await db.Tenants
            .Where(t => t.Id == tenantId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(t => t.CreatedAtUtc, createdAtUtc));

        Assert.Equal(1, updated);
    }

    private static async Task<IReadOnlyList<string>> ReadDatabaseNamesOrderedAsync(
        MsSqlWebApplicationFactory factory,
        string prefix)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantSetter>().SetSuperAdmin(true);
        var db = scope.ServiceProvider.GetRequiredService<PosDbContext>();

        return await db.Tenants
            .AsNoTracking()
            .Where(t => t.Name.StartsWith(prefix))
            .OrderBy(t => t.Name)
            .ThenBy(t => t.Id)
            .Select(t => t.Name)
            .ToListAsync();
    }

    private static async Task<int> CountSeededByStatusAsync(
        MsSqlWebApplicationFactory factory,
        string prefix,
        Pos.Domain.Enums.TenantStatus status)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantSetter>().SetSuperAdmin(true);
        var db = scope.ServiceProvider.GetRequiredService<PosDbContext>();

        return await db.Tenants
            .AsNoTracking()
            .CountAsync(t => t.Name.StartsWith(prefix) && t.Status == status);
    }

    private static async Task<(int Total, int Active, int PendingProvisioning, int Suspended, int CreatedThisMonth)>
        ReadDatabaseSummaryAsync(MsSqlWebApplicationFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantSetter>().SetSuperAdmin(true);
        var db = scope.ServiceProvider.GetRequiredService<PosDbContext>();

        DateTime nowUtc = DateTime.UtcNow;
        DateTime monthStartUtc = new(nowUtc.Year, nowUtc.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        DateTime nextMonthStartUtc = monthStartUtc.AddMonths(1);

        var row = await db.Tenants
            .AsNoTracking()
            .GroupBy(_ => 1)
            .Select(group => new
            {
                Total = group.Count(),
                Active = group.Count(t => t.Status == Pos.Domain.Enums.TenantStatus.Active),
                PendingProvisioning = group.Count(t =>
                    t.Status == Pos.Domain.Enums.TenantStatus.PendingProvisioning),
                Suspended = group.Count(t => t.Status == Pos.Domain.Enums.TenantStatus.Suspended),
                CreatedThisMonth = group.Count(t =>
                    t.CreatedAtUtc >= monthStartUtc && t.CreatedAtUtc < nextMonthStartUtc)
            })
            .SingleOrDefaultAsync();

        return row is null
            ? (0, 0, 0, 0, 0)
            : (row.Total, row.Active, row.PendingProvisioning, row.Suspended, row.CreatedThisMonth);
    }

    private static async Task SeedSuperAdminAsync(MsSqlWebApplicationFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var seeder = scope.ServiceProvider.GetRequiredService<SuperAdminSeeder>();
        await seeder.SeedAsync();
    }

    private static HttpClient CreateClient(MsSqlWebApplicationFactory factory, string bearerToken)
    {
        var client = factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        client.DefaultRequestHeaders.Add("X-Forwarded-For", $"10.92.0.{Random.Shared.Next(1, 250)}");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
        return client;
    }

    private static async Task<string> CreateSuperAdminTokenAsync(MsSqlWebApplicationFactory factory)
    {
        await SeedSuperAdminAsync(factory);

        using var scope = factory.Services.CreateScope();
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
        using var client = factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });
        client.DefaultRequestHeaders.Add("X-Forwarded-For", $"10.93.0.{Random.Shared.Next(1, 250)}");

        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, password));
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"Login falló para '{email}': {body}");

        var payload = await response.Content.ReadFromJsonAsync<LoginResponse>(s_jsonOptions);
        Assert.NotNull(payload);
        Assert.False(string.IsNullOrWhiteSpace(payload.Token));
        return payload.Token!;
    }
}
