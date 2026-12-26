using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pos.Domain.Common;
using Pos.Domain.Entities;
using Pos.Domain.Interfaces;
using Pos.Domain.Models;
using Pos.Domain.ValueObjects;
using Pos.Infrastructure.Persistence.Context;
using Pos.IntegrationTests.Fixtures;
using Pos.IntegrationTests.Support;
using Xunit;
using Xunit.Abstractions;

namespace Pos.IntegrationTests;

[Collection("IntegrationTests")]
public class TenantIsolationIntegrationTests
{
    private readonly MsSqlTestFixture _fixture;
    private readonly ITestOutputHelper _output;

    public TenantIsolationIntegrationTests(MsSqlTestFixture fixture, ITestOutputHelper output)
    {
        _fixture = fixture;
        _output = output;
    }

    [Fact]
    public async Task TenantIsolation_TenantAUser_MustNeverSeeTenantBData_ForCategoriesAndProducts()
    {
        // 1. Arrange: Create two tenants and seed data using DbContexts bound to each tenant
        Guid tenantAId = Guid.NewGuid();
        Guid tenantBId = Guid.NewGuid();

        // Seed Tenant A Data
        using (var dbA = _fixture.CreateDbContext(tenantAId))
        {
            var catA1 = Category.Create(tenantAId, "Cat A1 Active", "Active cat for Tenant A", TimeProvider.System);
            var catA2 = Category.Create(tenantAId, "Cat A2 Inactive", "Inactive cat for Tenant A", TimeProvider.System);
            catA2.Deactivate(TimeProvider.System);

            var prodA1 = Product.Create(tenantAId, "Prod A1 Active", Sku.Create("SKU-A1"), Money.Create(10.0m), catA1.Id, TimeProvider.System);
            var prodA2 = Product.Create(tenantAId, "Prod A2 Inactive", Sku.Create("SKU-A2"), Money.Create(20.0m), catA1.Id, TimeProvider.System);
            prodA2.Deactivate(TimeProvider.System);

            dbA.Categories.AddRange(catA1, catA2);
            dbA.Products.AddRange(prodA1, prodA2);
            await dbA.SaveChangesAsync();
        }

        // Seed Tenant B Data
        using (var dbB = _fixture.CreateDbContext(tenantBId))
        {
            var catB1 = Category.Create(tenantBId, "Cat B1 Active", "Active cat for Tenant B", TimeProvider.System);
            var catB2 = Category.Create(tenantBId, "Cat B2 Inactive", "Inactive cat for Tenant B", TimeProvider.System);
            catB2.Deactivate(TimeProvider.System);

            var prodB1 = Product.Create(tenantBId, "Prod B1 Active", Sku.Create("SKU-B1"), Money.Create(30.0m), catB1.Id, TimeProvider.System);
            var prodB2 = Product.Create(tenantBId, "Prod B2 Inactive", Sku.Create("SKU-B2"), Money.Create(40.0m), catB1.Id, TimeProvider.System);
            prodB2.Deactivate(TimeProvider.System);

            dbB.Categories.AddRange(catB1, catB2);
            dbB.Products.AddRange(prodB1, prodB2);
            await dbB.SaveChangesAsync();
        }

        // 2. Act & Assert: Query repositories as Tenant A User
        var spA = _fixture.CreateServiceProvider(tenantAId);
        using var scopeA = spA.CreateScope();
        var catRepo = scopeA.ServiceProvider.GetRequiredService<ICategoryRepository>();
        var prodRepo = scopeA.ServiceProvider.GetRequiredService<IProductRepository>();

        // Case 1: isActive = null (Fetch ALL items of tenant)
        var (categoriesNull, _) = await catRepo.GetPagedAsync(new CategoryListFilter(1, 100, null, IsActive: null));
        var (productsNull, _) = await prodRepo.GetPagedAsync(new ProductListFilter(1, 100, null, IsActive: null));

        _output.WriteLine($"[isActive = null] Categories retrieved: {categoriesNull.Count}, Products retrieved: {productsNull.Count}");
        foreach (var c in categoriesNull) _output.WriteLine($"  Cat: {c.Name}, TenantId: {c.TenantId}");

        // ASSERT: Must NOT contain any items belonging to Tenant B, must contain 2 items for Tenant A
        Assert.Equal(2, categoriesNull.Count);
        Assert.All(categoriesNull, c => Assert.Equal(tenantAId, c.TenantId));
        Assert.Equal(2, productsNull.Count);
        Assert.All(productsNull, p => Assert.Equal(tenantAId, p.TenantId));

        // Case 2: isActive = true (Fetch active items only)
        var (categoriesTrue, _) = await catRepo.GetPagedAsync(new CategoryListFilter(1, 100, null, IsActive: true));
        var (productsTrue, _) = await prodRepo.GetPagedAsync(new ProductListFilter(1, 100, null, IsActive: true));

        Assert.Single(categoriesTrue);
        Assert.All(categoriesTrue, c => { Assert.Equal(tenantAId, c.TenantId); Assert.True(c.IsActive); });
        Assert.Single(productsTrue);
        Assert.All(productsTrue, p => { Assert.Equal(tenantAId, p.TenantId); Assert.True(p.IsActive); });

        // Case 3: isActive = false (Fetch inactive items only)
        var (categoriesFalse, _) = await catRepo.GetPagedAsync(new CategoryListFilter(1, 100, null, IsActive: false));
        var (productsFalse, _) = await prodRepo.GetPagedAsync(new ProductListFilter(1, 100, null, IsActive: false));

        Assert.Single(categoriesFalse);
        Assert.All(categoriesFalse, c => { Assert.Equal(tenantAId, c.TenantId); Assert.False(c.IsActive); });
        Assert.Single(productsFalse);
        Assert.All(productsFalse, p => { Assert.Equal(tenantAId, p.TenantId); Assert.False(p.IsActive); });
    }

    [Fact]
    public async Task TenantIsolation_UnresolvedTenantContext_MustReturnZeroRows_FailClosed()
    {
        // Arrange: DbContext without resolved tenant (currentTenantId = null)
        using var dbUnresolved = _fixture.CreateDbContext(tenantId: null);

        // Act: Query categories and products directly on unresolved context
        var categories = await dbUnresolved.Categories.ToListAsync();
        var products = await dbUnresolved.Products.ToListAsync();

        _output.WriteLine($"[Unresolved Context] Categories: {categories.Count}, Products: {products.Count}");

        // Assert FAIL-CLOSED: Must return 0 rows when tenant is unresolved!
        Assert.Empty(categories);
        Assert.Empty(products);
    }

    [Fact]
    public async Task TenantIsolation_TenantAUser_MustNeverSeeOrModifyTenantBUsers()
    {
        // 1. Arrange: Create two tenants and seed roles + users for each tenant + 1 SuperAdmin
        Guid tenantAId = Guid.NewGuid();
        Guid tenantBId = Guid.NewGuid();

        Role roleA, roleB;
        User userA, userB, superAdmin;
        using (var dbA = _fixture.CreateDbContext(tenantAId))
        {
            roleA = Role.Create(tenantAId, "RoleA", "Role for Tenant A", TimeProvider.System);
            dbA.Roles.Add(roleA);
            userA = User.Create(new Email("userA@tenantA.com"), new PasswordHash("hashA"), roleA.Id, tenantAId, "User", "A", TimeProvider.System);
            dbA.Users.Add(userA);
            await dbA.SaveChangesAsync();
        }

        using (var dbB = _fixture.CreateDbContext(tenantBId))
        {
            roleB = Role.Create(tenantBId, "RoleB", "Role for Tenant B", TimeProvider.System);
            dbB.Roles.Add(roleB);
            userB = User.Create(new Email("userB@tenantB.com"), new PasswordHash("hashB"), roleB.Id, tenantBId, "User", "B", TimeProvider.System);
            dbB.Users.Add(userB);
            await dbB.SaveChangesAsync();
        }

        using (var dbSuper = _fixture.CreateDbContext(tenantId: null))
        {
            var superAdminRole = await dbSuper.Roles.IgnoreQueryFilters().FirstOrDefaultAsync(r => r.Id == Role.SuperAdminRoleId);
            if (superAdminRole == null)
            {
                superAdminRole = Role.CreatePlatformRole(
                    Role.SuperAdminRoleId,
                    PlatformScope.TenantId,
                    PlatformRoles.SuperAdmin,
                    "Super Admin Role",
                    TimeProvider.System);
                dbSuper.Roles.Add(superAdminRole);
            }

            superAdmin = User.Create(new Email("superadmin@platform.com"), new PasswordHash("hashSuper"), superAdminRole.Id, null, "Super", "Admin", TimeProvider.System);
            dbSuper.Users.Add(superAdmin);
            await dbSuper.SaveChangesAsync();
        }

        // 2. Act & Assert: Query UserRepository as Tenant A
        var spA = _fixture.CreateServiceProvider(tenantAId);
        using var scopeA = spA.CreateScope();
        var userRepo = scopeA.ServiceProvider.GetRequiredService<IUserRepository>();

        // Case 1: GetPagedAsync must return ONLY userA (1 item), NEVER userB or superAdmin
        var (pagedUsers, count) = await userRepo.GetPagedAsync(1, 100, null, isActive: null);
        _output.WriteLine($"[User Isolation] Tenant A retrieved {pagedUsers.Count} users. Total: {count}");

        Assert.Contains(pagedUsers, u => u.Id == userA.Id);
        Assert.DoesNotContain(pagedUsers, u => u.Id == userB.Id);
        Assert.DoesNotContain(pagedUsers, u => u.Id == superAdmin.Id);
        Assert.All(pagedUsers, u => Assert.Equal(tenantAId, u.TenantId));

        // Case 2: GetByIdAsync for Tenant B user must return NULL
        var fetchedUserB = await userRepo.GetByIdAsync(userB.Id);
        Assert.Null(fetchedUserB);

        // Case 3: GetByIdAsync for SuperAdmin user must return NULL
        var fetchedSuperAdmin = await userRepo.GetByIdAsync(superAdmin.Id);
        Assert.Null(fetchedSuperAdmin);
    }

    [Fact]
    public async Task CrossTenantRoleAssignment_MustBeRejectedByDatabase()
    {
        Guid tenantAId = Guid.NewGuid();
        Guid tenantBId = Guid.NewGuid();

        Role roleB;
        using (var dbB = _fixture.CreateDbContext(tenantBId))
        {
            roleB = Role.Create(tenantBId, "RoleInTenantB", "Desc B", TimeProvider.System);
            dbB.Roles.Add(roleB);
            await dbB.SaveChangesAsync();
        }

        using (var dbA = _fixture.CreateDbContext(tenantAId))
        {
            // Intentar crear usuario en Tenant A asignándole un Rol que pertenece a Tenant B
            var userCross = User.Create(
                new Email("cross@tenantA.com"),
                new PasswordHash("hash"),
                roleB.Id, // RoleId de Tenant B
                tenantAId, // User de Tenant A
                "Cross",
                "User",
                TimeProvider.System);

            dbA.Users.Add(userCross);

            // Validar que la BD rechaza el guardado debido a la FK compuesta (TenantId, RoleId)
            var ex = await Assert.ThrowsAsync<DbUpdateException>(async () => await dbA.SaveChangesAsync());
            SqlExceptionAssert.AssertConstraintViolation(ex, "FK_Users_Roles_TenantId_RoleId");
        }
    }

    [Fact]
    public async Task PlatformUser_WithInvalidRoleId_MustBeRejectedByCheckConstraint()
    {
        // 1. Arrange: Attempt to create a platform user (TenantId = null) with an invalid RoleId (NOT SuperAdminRoleId)
        Guid randomInvalidRoleId = Guid.NewGuid();

        using (var dbSuper = _fixture.CreateDbContext(tenantId: null))
        {
            var invalidPlatformUser = User.Create(
                new Email("invalid_platform_user@platform.com"),
                new PasswordHash("hashSecret123!"),
                randomInvalidRoleId, // Invalid RoleId for platform user!
                tenantId: null,
                "Invalid",
                "PlatformUser",
                TimeProvider.System);

            dbSuper.Users.Add(invalidPlatformUser);

            // 2. Act & Assert: SQL Server CHECK CONSTRAINT (CK_Users_PlatformRole) must reject the save!
            var ex = await Assert.ThrowsAsync<DbUpdateException>(async () => await dbSuper.SaveChangesAsync());
            SqlExceptionAssert.AssertConstraintViolation(ex, "CK_Users_PlatformRole");
        }
    }

    [Fact]
    public async Task CreateUser_WithEmailAlreadyUsedInAnotherTenant_ShouldReturnConflict()
    {
        Guid tenantAId = Guid.NewGuid();
        Guid tenantBId = Guid.NewGuid();
        string sharedEmail = "shared@platform.com";

        // Create user in Tenant A
        using (var dbA = _fixture.CreateDbContext(tenantAId))
        {
            var roleA = Role.Create(tenantAId, "RoleA", "Desc A", TimeProvider.System);
            dbA.Roles.Add(roleA);
            var userA = User.Create(new Email(sharedEmail), new PasswordHash("hashA"), roleA.Id, tenantAId, "User", "A", TimeProvider.System);
            dbA.Users.Add(userA);
            await dbA.SaveChangesAsync();
        }

        // Seed Role for Tenant B
        Role roleB;
        using (var dbB = _fixture.CreateDbContext(tenantBId))
        {
            roleB = Role.Create(tenantBId, "RoleB", "Desc B", TimeProvider.System);
            dbB.Roles.Add(roleB);
            await dbB.SaveChangesAsync();
        }

        // Try to create user in Tenant B via CommandHandler with same email
        var spB = _fixture.CreateServiceProvider(tenantBId);
        using var scopeB = spB.CreateScope();
        var dispatcher = scopeB.ServiceProvider.GetRequiredService<Pos.Application.Common.Interfaces.IDispatcher>();

        var command = new Pos.Application.Users.Commands.CreateUserCommand(
            "User", "B", sharedEmail, "Password123!", roleB.Id);

        var result = await dispatcher.SendAsync(command);

        Assert.False(result.IsSuccess);
        Assert.Equal(Pos.Domain.Common.ErrorType.Conflict, result.Error.Type);
    }

    [Fact]
    public async Task OutboxProcessor_TenantContext_IsResolvedForEventHandler()
    {
        // 1. Arrange
        Guid tenantId = Guid.NewGuid();
        DummyTenantIntegrationEventHandler.Reset();
        var dummyEvent = new DummyTenantIntegrationEvent();

        using (var db = _fixture.CreateDbContext(tenantId))
        {
            var cat = Pos.Domain.Entities.Category.Create(tenantId, "Test Cat", "Desc", TimeProvider.System);
            db.Categories.Add(cat);

            string json = System.Text.Json.JsonSerializer.Serialize(dummyEvent);
            // OccurredOnUtc con fecha anterior (-5 años) garantiza determinísticamente que el mensaje se procese primero en el batch
            var message = Pos.Infrastructure.Persistence.Outbox.OutboxMessage.Create(
                dummyEvent.Id,
                tenantId,
                typeof(DummyTenantIntegrationEvent).AssemblyQualifiedName!,
                json,
                dummyEvent.OccurredOnUtc.AddYears(-5)
            );

            db.OutboxMessages.Add(message);
            await db.SaveChangesAsync();
        }

        var sp = _fixture.CreateServiceProvider(null); // BackgroundService context (sin tenant)

        var outboxProcessor = new Pos.Api.BackgroundServices.OutboxProcessorBackgroundService(
            sp.GetRequiredService<Microsoft.Extensions.DependencyInjection.IServiceScopeFactory>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<Pos.Api.BackgroundServices.OutboxProcessorBackgroundService>>(),
            Microsoft.Extensions.Options.Options.Create(new Pos.Api.Options.OutboxSettings { PollingIntervalSeconds = 1 }),
            TimeProvider.System
        );

        // 2. Act — invocación única. OccurredOnUtc anterior garantiza la ordenación en la consulta del Outbox.
        await outboxProcessor.ProcessOutboxMessagesAsync(CancellationToken.None);

        // 3. Assert
        using (var dbVerify = _fixture.CreateDbContext(tenantId))
        {
            var processedMessage = await dbVerify.OutboxMessages.FirstOrDefaultAsync(m => m.Id == dummyEvent.Id);
            Assert.NotNull(processedMessage);
            Assert.NotNull(processedMessage.ProcessedOnUtc);
            Assert.Null(processedMessage.Error);
        }

        Assert.True(DummyTenantIntegrationEventHandler.HitCount > 0, "El manejador nunca fue invocado.");
        Assert.Equal(tenantId, DummyTenantIntegrationEventHandler.LastResolvedTenantId);
        Assert.False(DummyTenantIntegrationEventHandler.LastResolvedIsSuperAdmin);
    }
}

public class DummyTenantIntegrationEvent : Pos.Application.IntegrationEvents.Contracts.IIntegrationEvent
{
    public Guid Id { get; } = Guid.NewGuid();
    public DateTimeOffset OccurredOnUtc { get; } = DateTimeOffset.UtcNow;
}

#pragma warning disable CA1711
public class DummyTenantIntegrationEventHandler : Pos.Application.Common.Interfaces.IIntegrationEventHandler<DummyTenantIntegrationEvent>
{
    public static Guid? LastResolvedTenantId { get; private set; }
    public static bool LastResolvedIsSuperAdmin { get; private set; }
    public static int HitCount { get; private set; }

    private readonly Pos.Application.Common.Interfaces.ICurrentTenantContext _tenantContext;
    private readonly Pos.Domain.Interfaces.ICategoryRepository _categoryRepository;

    public DummyTenantIntegrationEventHandler(
        Pos.Application.Common.Interfaces.ICurrentTenantContext tenantContext,
        Pos.Domain.Interfaces.ICategoryRepository categoryRepository)
    {
        _tenantContext = tenantContext;
        _categoryRepository = categoryRepository;
    }

    public async Task HandleAsync(DummyTenantIntegrationEvent integrationEvent, CancellationToken cancellationToken = default)
    {
        LastResolvedTenantId = _tenantContext.TenantId;
        LastResolvedIsSuperAdmin = _tenantContext.IsSuperAdmin;
        HitCount++; // Increment immediately to prove it was invoked
        var (cats, _) = await _categoryRepository.GetPagedAsync(new CategoryListFilter(1, 10), cancellationToken);
    }

    public static void Reset()
    {
        LastResolvedTenantId = null;
        LastResolvedIsSuperAdmin = false;
        HitCount = 0;
    }
}
