using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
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
/// SLICE F1.K.3-API: reintentos seguros y transacciones del alta de productos contra SQL Server real.
/// Verifica limpieza del ChangeTracker en cada reintento, commit ambiguo sin reejecución y
/// reversión de la transacción (incluido el contador SKU) cuando el Result es fallido.
/// </summary>
[Collection("IntegrationTests")]
public class ProductTransactionSafetyIntegrationTests
{
    private static readonly string[] RequiredPermissions =
    [
        Permissions.Categories.Create,
        Permissions.Products.Create,
        Permissions.Products.View,
        Permissions.Inventory.View,
        Permissions.Inventory.AdjustStock
    ];

    private readonly MsSqlTestFixture _fixture;
    private readonly ITestOutputHelper _output;

    public ProductTransactionSafetyIntegrationTests(MsSqlTestFixture fixture, ITestOutputHelper output)
    {
        _fixture = fixture;
        _output = output;
    }

    [Fact]
    public async Task CreateProduct_FunctionalHttp_FailedResultRollsBackSkuCounterAndAmbiguousCommitIsNotReplayed()
    {
        var commitInterceptor = new FailAfterCommitInterceptor();
        using var factory = new MsSqlWebApplicationFactory(
            _fixture.ConnectionString,
            commandInterceptors: [commitInterceptor]);
        var (client, user, _) = await AuthenticatedClientFactory.CreateAuthenticatedClientAsync(
            factory,
            permissions: RequiredPermissions);
        Guid tenantId = user.TenantId ?? throw new InvalidOperationException("El usuario debe pertenecer a un tenant.");
        Guid categoryId = await CreateCategoryAsync(client, "Functional");

        // 1. Sin almacén por defecto el provisionamiento devuelve Result fallido dentro de la transacción.
        var failedResponse = await client.PostAsJsonAsync("/api/v1/products", new
        {
            name = "Producto fallido sin almacen",
            priceAmount = 10.00m,
            categoryId,
            initialStock = 4m
        });
        string failedBody = await failedResponse.Content.ReadAsStringAsync();
        failedResponse.StatusCode.Should().Be(HttpStatusCode.Conflict, because: failedBody);
        ReadErrorCode(failedBody).Should().Be("Product.InitialStockWarehouseNotFound");

        await using (var scope = await CreateTenantScopeAsync(factory, tenantId))
        {
            var db = scope.ServiceProvider.GetRequiredService<PosDbContext>();
            (await db.Products.CountAsync()).Should().Be(0);
            (await db.Set<StockLevel>().CountAsync()).Should().Be(0);
            (await db.Set<InventoryMovement>().CountAsync()).Should().Be(0);
        }

        // 2. Tras aprovisionar el almacén, el SKU reinicia en 000001 porque el contador revirtió con el Result fallido.
        await SeedWarehouseAsync(factory, tenantId);
        var createdResponse = await client.PostAsJsonAsync("/api/v1/products", new
        {
            name = "Producto con stock inicial",
            priceAmount = 10.00m,
            categoryId,
            initialStock = 4m
        });
        string createdBody = await createdResponse.Content.ReadAsStringAsync();
        createdResponse.StatusCode.Should().Be(HttpStatusCode.Created, because: createdBody);
        using (var createdDocument = JsonDocument.Parse(createdBody))
        {
            createdDocument.RootElement.GetProperty("sku").GetString().Should().Be("PRD-000001");
        }

        await using (var scope = await CreateTenantScopeAsync(factory, tenantId))
        {
            var db = scope.ServiceProvider.GetRequiredService<PosDbContext>();
            (await db.Products.CountAsync()).Should().Be(1);
            (await db.Set<StockLevel>().SingleAsync()).QuantityAvailable.Should().Be(4m);
            (await db.Set<InventoryMovement>().SingleAsync()).Quantity.Should().Be(4m);
            (await db.TenantSequences.SingleAsync()).LastValue.Should().Be(1);
        }

        // 3. Commit ambiguo: la excepción transitoria ocurre después de que SQL Server confirmó.
        //    La operación no debe reejecutarse (no se duplican productos ni movimientos).
        commitInterceptor.ArmFailAfterCommit();
        var ambiguousResponse = await client.PostAsJsonAsync("/api/v1/products", new
        {
            name = "Producto con commit ambiguo",
            priceAmount = 12.00m,
            categoryId
        });
        string ambiguousBody = await ambiguousResponse.Content.ReadAsStringAsync();
        ambiguousResponse.StatusCode.Should().Be(HttpStatusCode.InternalServerError, because: ambiguousBody);
        commitInterceptor.TriggerCount.Should().Be(1);

        await using (var scope = await CreateTenantScopeAsync(factory, tenantId))
        {
            var db = scope.ServiceProvider.GetRequiredService<PosDbContext>();
            var skus = (await db.Products.AsNoTracking().ToListAsync())
                .Select(p => p.Sku.Value)
                .OrderBy(sku => sku, StringComparer.Ordinal)
                .ToList();
            skus.Should().Equal("PRD-000001", "PRD-000002");
            (await db.Set<StockLevel>().CountAsync()).Should().Be(1);
            (await db.Set<InventoryMovement>().CountAsync()).Should().Be(1);
            (await db.TenantSequences.SingleAsync()).LastValue.Should().Be(2);
        }

        _output.WriteLine(
            $"[Functional] tenant={tenantId} failedResultRollback=true sku1=PRD-000001 " +
            "ambiguousCommitNoReplay=true products=2 stockLevels=1 movements=1");
    }

    [Fact]
    public async Task CreateProduct_CrossTenant_FailedResultRollbackAndSkuSequenceStayIsolated()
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
        await SeedWarehouseAsync(factory, tenantB);

        // A falla con Result sin almacén por defecto: su contador debe revertirse.
        var failedAResponse = await clientA.PostAsJsonAsync("/api/v1/products", new
        {
            name = "Producto A fallido",
            priceAmount = 9.00m,
            categoryId = categoryA,
            initialStock = 2m
        });
        string failedABody = await failedAResponse.Content.ReadAsStringAsync();
        failedAResponse.StatusCode.Should().Be(HttpStatusCode.Conflict, because: failedABody);
        ReadErrorCode(failedABody).Should().Be("Product.InitialStockWarehouseNotFound");

        // B crea con su propio contador independiente: empieza en 000001.
        var createdBResponse = await clientB.PostAsJsonAsync("/api/v1/products", new
        {
            name = "Producto B con stock",
            priceAmount = 11.00m,
            categoryId = categoryB,
            initialStock = 3m
        });
        string createdBBody = await createdBResponse.Content.ReadAsStringAsync();
        createdBResponse.StatusCode.Should().Be(HttpStatusCode.Created, because: createdBBody);
        Guid productB;
        using (var documentB = JsonDocument.Parse(createdBBody))
        {
            documentB.RootElement.GetProperty("sku").GetString().Should().Be("PRD-000001");
            productB = documentB.RootElement.GetProperty("id").GetGuid();
        }

        // A aprovisiona su almacén y crea: también empieza en 000001 porque el fallo revirtió su secuencia.
        await SeedWarehouseAsync(factory, tenantA);
        var createdAResponse = await clientA.PostAsJsonAsync("/api/v1/products", new
        {
            name = "Producto A con stock",
            priceAmount = 10.00m,
            categoryId = categoryA,
            initialStock = 2m
        });
        string createdABody = await createdAResponse.Content.ReadAsStringAsync();
        createdAResponse.StatusCode.Should().Be(HttpStatusCode.Created, because: createdABody);
        Guid productA;
        using (var documentA = JsonDocument.Parse(createdABody))
        {
            documentA.RootElement.GetProperty("sku").GetString().Should().Be("PRD-000001");
            productA = documentA.RootElement.GetProperty("id").GetGuid();
        }

        // Aislamiento HTTP cross-tenant: cada tenant solo ve su producto y su stock.
        (await clientA.GetAsync($"/api/v1/products/{productB}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await clientB.GetAsync($"/api/v1/products/{productA}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await clientA.GetAsync($"/api/v1/inventory/products/{productB}/stock")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await clientB.GetAsync($"/api/v1/inventory/products/{productA}/stock")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        await AssertTenantStateAsync(factory, tenantA, expectedStock: 2m);
        await AssertTenantStateAsync(factory, tenantB, expectedStock: 3m);

        _output.WriteLine(
            $"[CrossTenant] tenantA={tenantA} tenantB={tenantB} skuA=PRD-000001 skuB=PRD-000001 " +
            "isolated=true");
    }

    [Fact]
    public async Task CreateProduct_TransientTimeoutOnce_RetriesWithCleanTrackerAndPersistsExactlyOneAggregate()
    {
        var insertInterceptor = new FailOnceOnProductInsertInterceptor();
        using var factory = new MsSqlWebApplicationFactory(
            _fixture.ConnectionString,
            commandInterceptors: [insertInterceptor]);
        var (client, user, _) = await AuthenticatedClientFactory.CreateAuthenticatedClientAsync(
            factory,
            permissions: RequiredPermissions);
        Guid tenantId = user.TenantId ?? throw new InvalidOperationException("El usuario debe pertenecer a un tenant.");
        await SeedWarehouseAsync(factory, tenantId);
        Guid categoryId = await CreateCategoryAsync(client, "Retry");

        var response = await client.PostAsJsonAsync("/api/v1/products", new
        {
            name = "Producto con reintento transitorio",
            priceAmount = 15.00m,
            categoryId,
            initialStock = 5m
        });
        string body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.Created, because: body);
        using (var document = JsonDocument.Parse(body))
        {
            document.RootElement.GetProperty("sku").GetString().Should().Be("PRD-000001");
        }

        insertInterceptor.FailureCount.Should().Be(1);

        await using (var scope = await CreateTenantScopeAsync(factory, tenantId))
        {
            var db = scope.ServiceProvider.GetRequiredService<PosDbContext>();
            (await db.Products.CountAsync()).Should().Be(1);
            var stockLevel = await db.Set<StockLevel>().SingleAsync();
            stockLevel.QuantityAvailable.Should().Be(5m);
            var movement = await db.Set<InventoryMovement>().SingleAsync();
            movement.Quantity.Should().Be(5m);
            (await db.TenantSequences.SingleAsync()).LastValue.Should().Be(1);
        }

        _output.WriteLine(
            $"[Retry] tenant={tenantId} transientFailures={insertInterceptor.FailureCount} " +
            "products=1 stockLevels=1 movements=1");
    }

    private static async Task AssertTenantStateAsync(
        MsSqlWebApplicationFactory factory,
        Guid tenantId,
        decimal expectedStock)
    {
        await using var scope = await CreateTenantScopeAsync(factory, tenantId);
        var db = scope.ServiceProvider.GetRequiredService<PosDbContext>();

        (await db.Products.CountAsync()).Should().Be(1);
        (await db.Set<StockLevel>().SingleAsync()).QuantityAvailable.Should().Be(expectedStock);
        (await db.Set<InventoryMovement>().SingleAsync()).Quantity.Should().Be(expectedStock);
        (await db.TenantSequences.SingleAsync()).LastValue.Should().Be(1);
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

    private static async Task<Guid> SeedWarehouseAsync(MsSqlWebApplicationFactory factory, Guid tenantId)
    {
        using var scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantSetter>().SetSuperAdmin(true);
        var db = scope.ServiceProvider.GetRequiredService<PosDbContext>();

        var address = Address.Create("Av. Transacciones 100", "Lima", "15001", "PE");
        var branch = Branch.Create(
            tenantId,
            $"Sucursal_{Guid.CreateVersion7():N}"[..20],
            address,
            "+51123456789",
            TimeProvider.System);
        db.Branches.Add(branch);

        var warehouse = Warehouse.Create(
            tenantId,
            branch.Id,
            $"Almacen_{Guid.CreateVersion7():N}"[..20],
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
            name = $"Cat_Tx_{suffix}_{Guid.CreateVersion7():N}"[..30],
            description = $"Categoría para {suffix}"
        });
        string body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.Created, because: body);
        using var document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty("id").GetGuid();
    }

    private static string? ReadErrorCode(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.TryGetProperty("code", out var codeElement)
            ? codeElement.GetString()
            : null;
    }

    private sealed class FailOnceOnProductInsertInterceptor : DbCommandInterceptor
    {
        private int _remainingFailures = 1;
        private int _failureCount;

        public int FailureCount => Volatile.Read(ref _failureCount);

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            ThrowIfProductInsert(command);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            ThrowIfProductInsert(command);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        private void ThrowIfProductInsert(DbCommand command)
        {
            ArgumentNullException.ThrowIfNull(command);

            if (command.Transaction is not null
                && command.CommandText.Contains("INSERT INTO", StringComparison.OrdinalIgnoreCase)
                && command.CommandText.Contains("Products", StringComparison.OrdinalIgnoreCase)
                && Interlocked.Exchange(ref _remainingFailures, 0) == 1)
            {
                Interlocked.Increment(ref _failureCount);
                throw new TimeoutException("Fallo transitorio simulado antes de insertar el producto.");
            }
        }
    }

    private sealed class FailAfterCommitInterceptor : DbTransactionInterceptor
    {
        private int _failNextAfterCommit;
        private int _triggerCount;

        public int TriggerCount => Volatile.Read(ref _triggerCount);

        public void ArmFailAfterCommit() => Interlocked.Exchange(ref _failNextAfterCommit, 1);

        public override async Task TransactionCommittedAsync(
            DbTransaction transaction,
            TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            await base.TransactionCommittedAsync(transaction, eventData, cancellationToken).ConfigureAwait(false);

            if (Interlocked.Exchange(ref _failNextAfterCommit, 0) == 1)
            {
                Interlocked.Increment(ref _triggerCount);
                throw new TimeoutException("Fallo transitorio simulado después de confirmar la transacción.");
            }
        }
    }
}
