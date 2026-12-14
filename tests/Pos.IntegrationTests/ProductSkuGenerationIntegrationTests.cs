using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Pos.Application.Common.Authorization;
using Pos.Domain.Entities;
using Pos.Domain.ValueObjects;
using Pos.Infrastructure.Multitenancy;
using Pos.Infrastructure.Persistence.Context;
using Pos.IntegrationTests.Fixtures;
using Xunit;
using Xunit.Abstractions;

namespace Pos.IntegrationTests;

/// <summary>
/// Pruebas de integración reales contra SQL Server para la generación de SKU
/// automático por tenant (ADR 0042).
/// </summary>
[Collection("IntegrationTests")]
public class ProductSkuGenerationIntegrationTests
{
    private static readonly string[] RequiredPermissions =
    [
        Permissions.Categories.Create,
        Permissions.Products.Create,
        Permissions.Products.Update,
        Permissions.Products.View,
        Permissions.Inventory.AdjustStock
    ];

    private readonly MsSqlTestFixture _fixture;
    private readonly ITestOutputHelper _output;

    public ProductSkuGenerationIntegrationTests(MsSqlTestFixture fixture, ITestOutputHelper output)
    {
        _fixture = fixture;
        _output = output;
    }

    [Fact]
    public async Task AutoSku_SequentialAndManualSemantics_ReturnsStableCodesAndPreservesSkuOnUpdate()
    {
        using var factory = new MsSqlWebApplicationFactory(_fixture.ConnectionString);
        var (client, user, _) = await AuthenticatedClientFactory.CreateAuthenticatedClientAsync(
            factory,
            permissions: RequiredPermissions);
        Guid tenantId = user.TenantId ?? throw new InvalidOperationException("El usuario debe pertenecer a un tenant.");
        Guid warehouseId = await SeedWarehouseAsync(factory, tenantId);
        Guid categoryId = await CreateCategoryAsync(client, "A");

        // 1. Dos creaciones sin SKU reciben la secuencia del tenant.
        var first = await CreateProductAsync(client, categoryId, "Primer producto", sku: null);
        first.Sku.Should().Be("PRD-000001");

        var second = await CreateProductAsync(client, categoryId, "Segundo producto", sku: null);
        second.Sku.Should().Be("PRD-000002");

        // 2. Un SKU manual se respeta y se normaliza igual que antes.
        var manual = await CreateProductAsync(client, categoryId, "Producto manual", sku: " manual-abc ");
        manual.Sku.Should().Be("MANUAL-ABC");

        // 3. Un SKU manual duplicado devuelve 409 con código estable.
        var duplicateResponse = await client.PostAsJsonAsync("/api/v1/products", new
        {
            name = "Producto duplicado",
            sku = "MANUAL-ABC",
            priceAmount = 5.00m,
            currency = "USD",
            categoryId
        });
        string duplicateBody = await duplicateResponse.Content.ReadAsStringAsync();
        duplicateResponse.StatusCode.Should().Be(HttpStatusCode.Conflict, because: duplicateBody);
        ReadErrorCode(duplicateBody).Should().Be("Product.SkuAlreadyExists");

        // 4. Con movimientos de inventario, la actualización no expone ni altera el SKU.
        var movementResponse = await client.PostAsJsonAsync("/api/v1/inventory/movements", new
        {
            productId = first.Id,
            warehouseId,
            quantity = 3m,
            movementType = "Adjustment",
            notes = "Movimiento para probar la inmutabilidad del SKU"
        });
        string movementBody = await movementResponse.Content.ReadAsStringAsync();
        movementResponse.StatusCode.Should().Be(HttpStatusCode.Created, because: movementBody);

        var updateResponse = await client.PatchAsJsonAsync($"/api/v1/products/{first.Id}", new
        {
            name = "Primer producto renombrado",
            categoryId
        });
        string updateBody = await updateResponse.Content.ReadAsStringAsync();
        updateResponse.StatusCode.Should().Be(HttpStatusCode.OK, because: updateBody);

        var reloaded = await GetProductAsync(client, first.Id);
        reloaded.Sku.Should().Be("PRD-000001");

        _output.WriteLine(
            $"[AutoSku] tenant={tenantId} sku1={first.Sku} sku2={second.Sku} manual={manual.Sku} " +
            "duplicate=409 updatePreservesSku=true");
    }

    [Fact]
    public async Task AutoSku_CrossTenant_EachTenantStartsAtOneAndSharesManualSkuWithoutLeak()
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
        tenantA.Should().NotBe(tenantB);

        Guid categoryA = await CreateCategoryAsync(clientA, "A");
        Guid categoryB = await CreateCategoryAsync(clientB, "B");

        // Cada tenant posee su propio contador: ambos empiezan en 000001.
        var autoA = await CreateProductAsync(clientA, categoryA, "Producto auto A", sku: null);
        var autoB = await CreateProductAsync(clientB, categoryB, "Producto auto B", sku: null);
        autoA.Sku.Should().Be("PRD-000001");
        autoB.Sku.Should().Be("PRD-000001");

        // El mismo SKU manual puede existir en ambos tenants sin colisión.
        var sharedA = await CreateProductAsync(clientA, categoryA, "Producto compartido A", sku: "SHARED-001");
        var sharedB = await CreateProductAsync(clientB, categoryB, "Producto compartido B", sku: "SHARED-001");
        sharedA.Sku.Should().Be("SHARED-001");
        sharedB.Sku.Should().Be("SHARED-001");

        // El listado de A no filtra el producto de B pese al SKU compartido.
        var listResponse = await clientA.GetAsync(
            "/api/v1/products?searchTerm=SHARED-001&pageNumber=1&pageSize=100");
        string listBody = await listResponse.Content.ReadAsStringAsync();
        listResponse.StatusCode.Should().Be(HttpStatusCode.OK, because: listBody);

        using var listDocument = JsonDocument.Parse(listBody);
        listDocument.RootElement.GetProperty("totalCount").GetInt32().Should().Be(1);
        listDocument.RootElement.GetProperty("items")[0].GetProperty("id").GetGuid().Should().Be(sharedA.Id);

        _output.WriteLine(
            $"[AutoSku][Isolation] tenantA={tenantA} tenantB={tenantB} " +
            $"firstA={autoA.Sku} firstB={autoB.Sku} sharedA={sharedA.Id} sharedB={sharedB.Id}");
    }

    [Fact]
    public async Task AutoSku_ConcurrentCreations_ProduceDistinctSkusWithoutServerErrors()
    {
        const int concurrentCreations = 8;

        using var factory = new MsSqlWebApplicationFactory(_fixture.ConnectionString);
        var (client, user, _) = await AuthenticatedClientFactory.CreateAuthenticatedClientAsync(
            factory,
            permissions: RequiredPermissions);
        Guid tenantId = user.TenantId ?? throw new InvalidOperationException("El usuario debe pertenecer a un tenant.");
        Guid categoryId = await CreateCategoryAsync(client, "C");

        var requests = Enumerable.Range(0, concurrentCreations)
            .Select(index => client.PostAsJsonAsync("/api/v1/products", new
            {
                name = $"Producto concurrente {index} {Guid.CreateVersion7():N}"[..40],
                priceAmount = 1.00m,
                currency = "USD",
                categoryId
            }))
            .ToArray();

        var responses = await Task.WhenAll(requests);
        var skus = new List<string>(concurrentCreations);

        try
        {
            foreach (var response in responses)
            {
                string body = await response.Content.ReadAsStringAsync();
                response.StatusCode.Should().Be(HttpStatusCode.Created, because: body);

                using var document = JsonDocument.Parse(body);
                skus.Add(document.RootElement.GetProperty("sku").GetString()!);
            }
        }
        finally
        {
            foreach (var response in responses)
            {
                response.Dispose();
            }
        }

        skus.Should().OnlyHaveUniqueItems();
        skus.Should().HaveCount(concurrentCreations);
        skus.Should().OnlyContain(sku => sku.StartsWith("PRD-", StringComparison.Ordinal));

        _output.WriteLine($"[AutoSku][Concurrency] count={skus.Count} distinct=true first={skus[0]} last={skus[^1]}");
    }

    private static async Task<Guid> SeedWarehouseAsync(MsSqlWebApplicationFactory factory, Guid tenantId)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantSetter>().SetSuperAdmin(true);
        var db = scope.ServiceProvider.GetRequiredService<PosDbContext>();

        var address = Address.Create("Av. Secuencia 100", "Lima", "15001", "PE");
        var branch = Branch.Create(tenantId, $"Sucursal_{Guid.CreateVersion7():N}"[..20], address, "+51123456789", TimeProvider.System);
        db.Branches.Add(branch);

        var warehouse = Warehouse.Create(
            tenantId,
            branch.Id,
            $"Almacén_{Guid.CreateVersion7():N}"[..20],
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
            name = $"Cat_Sku_{suffix}_{Guid.CreateVersion7():N}"[..30],
            description = $"Categoría para secuencia {suffix}"
        });
        string body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.Created, because: body);
        using var document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty("id").GetGuid();
    }

    private static async Task<(Guid Id, string Sku)> CreateProductAsync(
        HttpClient client,
        Guid categoryId,
        string name,
        string? sku)
    {
        object payload = sku is null
            ? new { name, priceAmount = 9.99m, currency = "USD", categoryId }
            : new { name, sku, priceAmount = 9.99m, currency = "USD", categoryId };

        var response = await client.PostAsJsonAsync("/api/v1/products", payload);
        string body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.Created, because: body);

        using var document = JsonDocument.Parse(body);
        return (
            document.RootElement.GetProperty("id").GetGuid(),
            document.RootElement.GetProperty("sku").GetString()!);
    }

    private static async Task<(Guid Id, string Sku)> GetProductAsync(HttpClient client, Guid productId)
    {
        var response = await client.GetAsync($"/api/v1/products/{productId}");
        string body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, because: body);

        using var document = JsonDocument.Parse(body);
        return (
            document.RootElement.GetProperty("id").GetGuid(),
            document.RootElement.GetProperty("sku").GetString()!);
    }

    private static string ReadErrorCode(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty("code").GetString()!;
    }
}
