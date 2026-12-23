using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Pos.Application;
using Pos.Application.Common.Authorization;
using Pos.Application.Common.Interfaces;
using Pos.Domain.Common;
using Pos.Domain.Entities;
using Pos.Domain.Interfaces;
using Pos.Domain.ValueObjects;
using Pos.Infrastructure.ExternalServices.Dummy;
using Pos.Infrastructure.Multitenancy;
using Pos.Infrastructure.Persistence.Context;
using Pos.Infrastructure.Persistence.Interceptors;
using Pos.Infrastructure.Persistence.Repositories;
using Pos.Infrastructure.Persistence.Sequences;
using Pos.IntegrationTests.Support;
using Xunit;

namespace Pos.IntegrationTests.Fixtures;

public class TestTenantContext : ICurrentTenantContext, ITenantSetter
{
    private Guid? _tenantId;
    public Guid? TenantId => _tenantId;
    public bool IsSuperAdmin { get; set; }
    public bool HasTenant => TenantId.HasValue;

    public TestTenantContext(Guid? tenantId, bool isSuperAdmin = false)
    {
        _tenantId = tenantId;
        IsSuperAdmin = isSuperAdmin;
    }

    public void SetTenantId(Guid? tenantId)
    {
        _tenantId = tenantId;
        if (tenantId.HasValue)
        {
            IsSuperAdmin = false;
        }
    }

    public void SetSuperAdmin(bool isSuperAdmin)
    {
        IsSuperAdmin = isSuperAdmin;
    }
}

public class TestCurrentUserService : ICurrentUserService
{
    public Guid? UserId { get; set; }
    public string? UserEmail { get; set; }

    public TestCurrentUserService(Guid? userId = null, string? email = null)
    {
        UserId = userId;
        UserEmail = email;
    }
}

public class DummyTestEventBus : IEventBus
{
    public Task PublishAsync(Pos.Application.IntegrationEvents.Contracts.IIntegrationEvent integrationEvent, CancellationToken cancellationToken = default)
    {
        return Task.CompletedTask;
    }
}

public class MsSqlTestFixture : IAsyncLifetime, IDisposable
{
    private string _connectionString = string.Empty;

    public MsSqlTestFixture()
    {
    }

    public string ConnectionString => _connectionString;

    public async Task InitializeAsync()
    {
        // 1. Variable de entorno exclusiva de pruebas (M2)
        var envConn = Environment.GetEnvironmentVariable("IntegrationTests__ConnectionString");

        if (!string.IsNullOrWhiteSpace(envConn))
        {
            _connectionString = envConn;
        }
        else
        {
            var config = new ConfigurationBuilder()
                .AddJsonFile("appsettings.IntegrationTests.json", optional: true)
                .AddEnvironmentVariables()
                .Build();
            _connectionString = config["IntegrationTests:ConnectionString"]
                ?? "Server=localhost,1433;Database=PosIntegrationTests;User Id=sa;Password=Your_password123!;TrustServerCertificate=True;";
        }

        // 2. Validación Fail-Closed: prohibido ejecutar contra bases que no terminen en 'Tests'
        ValidateDatabaseName(_connectionString);

        // 3. Inicialización del esquema: recreación por defecto o preservación de base migrada por efbundle
        var skipEnsureDeleted = string.Equals(
            Environment.GetEnvironmentVariable("IntegrationTests__SkipEnsureDeleted"),
            "true",
            StringComparison.OrdinalIgnoreCase);

        using var dbContext = CreateDbContext(tenantId: null, isSuperAdmin: true);
        if (!skipEnsureDeleted)
        {
            await dbContext.Database.EnsureDeletedAsync();
        }
        await dbContext.Database.MigrateAsync();

        Console.ForegroundColor = ConsoleColor.Green;
        Console.WriteLine("==========================================================================");
        Console.WriteLine("✅ MS-SQL TEST FIXTURE INICIADO Y BASE CREADA:");
        Console.WriteLine($"   {ConnectionString}");
        Console.WriteLine("==========================================================================");
        Console.ResetColor();
    }

    public static void ValidateDatabaseName(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        var builder = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(connectionString);
        var databaseName = builder.InitialCatalog;
        if (string.IsNullOrWhiteSpace(databaseName) || !databaseName.EndsWith("Tests", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Operación abortada por seguridad: la base de datos de pruebas '{databaseName}' debe terminar en 'Tests' para prevenir la eliminación accidental de bases de desarrollo o producción.");
        }
    }

    public Task DisposeAsync()
    {
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        GC.SuppressFinalize(this);
    }

    public PosDbContext CreateDbContext(
        Guid? tenantId = null,
        bool? isSuperAdmin = null,
        params IInterceptor[] commandInterceptors)
    {
        var services = new ServiceCollection();
        bool superAdminFlag = isSuperAdmin ?? false;
        var tenantContext = new TestTenantContext(tenantId, superAdminFlag);
        var currentUserService = new TestCurrentUserService();

        services.AddScoped<ICurrentTenantContext>(_ => tenantContext);
        services.AddScoped<ICurrentUserService>(_ => currentUserService);
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<AuditSaveChangesInterceptor>();
        services.AddScoped<InsertOutboxMessagesInterceptor>();
        services.AddScoped<TenantSaveChangesInterceptor>();
        services.AddScoped<TenantSessionContextInterceptor>();
        var sp = services.BuildServiceProvider();

        var optionsBuilder = new DbContextOptionsBuilder<PosDbContext>();
        optionsBuilder.UsePosSqlServer(ConnectionString);
        optionsBuilder.AddPosSaveChangesInterceptors(sp);

        if (commandInterceptors.Length > 0)
        {
            optionsBuilder.AddCommandInterceptors(commandInterceptors);
        }

        var sessionContextInterceptor = sp.GetRequiredService<TenantSessionContextInterceptor>();

        return new PosDbContext(optionsBuilder.Options, sessionContextInterceptor: sessionContextInterceptor, currentTenantId: tenantId);
    }

    public IServiceProvider CreateServiceProvider(
        Guid? tenantId = null,
        bool? isSuperAdmin = null,
        Action<IServiceCollection>? configureServices = null,
        bool seedRolesIfMissing = true)
    {
        var services = new ServiceCollection();

        services.AddLogging(builder => builder.AddConsole().SetMinimumLevel(LogLevel.Warning));

        bool superAdminFlag = isSuperAdmin ?? (!tenantId.HasValue);
        services.AddScoped<TestTenantContext>(_ => new TestTenantContext(tenantId, superAdminFlag));
        services.AddScoped<ICurrentTenantContext>(sp => sp.GetRequiredService<TestTenantContext>());
        services.AddScoped<ITenantSetter>(sp => sp.GetRequiredService<TestTenantContext>());

        var testUserService = new TestCurrentUserService();
        services.AddScoped<ICurrentUserService>(_ => testUserService);
        services.AddScoped<TestCurrentUserService>(_ => testUserService);
        services.AddScoped<ISystemExecutionScope, Pos.Application.Common.Authorization.SystemExecutionScope>();

        services.AddScoped<AuditSaveChangesInterceptor>();
        services.AddScoped<InsertOutboxMessagesInterceptor>();
        services.AddScoped<TenantSaveChangesInterceptor>();
        services.AddScoped<TenantSessionContextInterceptor>();

        services.AddScoped<PosDbContext>(sp =>
        {
            var optionsBuilder = new DbContextOptionsBuilder<PosDbContext>();
            optionsBuilder.UsePosSqlServer(ConnectionString);
            optionsBuilder.AddPosSaveChangesInterceptors(sp);

            var sessionContextInterceptor = sp.GetRequiredService<TenantSessionContextInterceptor>();

            var tenantContext = sp.GetRequiredService<ICurrentTenantContext>();
            return new PosDbContext(optionsBuilder.Options, sessionContextInterceptor: sessionContextInterceptor, currentTenantId: tenantContext.TenantId);
        });

        services.AddScoped<IUnitOfWork>(sp =>
            new Pos.Infrastructure.Persistence.UnitOfWork(sp.GetRequiredService<PosDbContext>()));
        services.AddScoped<ITransactionManager, EfTransactionManager>();
        services.AddScoped<ISkuGenerator, SqlServerSkuGenerator>();
        services.AddScoped<IInitialStockProvisioner, Pos.Infrastructure.Persistence.Services.InitialStockProvisioner>();
        services.AddScoped<ITenantAdminConcurrencyGuard, Pos.Infrastructure.Persistence.SqlServerTenantAdminConcurrencyGuard>();

        services.AddScoped<ITenantRepository, TenantRepository>();
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IRoleRepository, RoleRepository>();
        services.AddScoped<IPasswordHasher, Pos.Infrastructure.Authentication.PasswordHasher>();
        services.AddScoped<IDummyPasswordHash, Pos.Infrastructure.Authentication.DummyPasswordHash>();
        services.AddScoped<ILoginLockoutStore, Pos.Infrastructure.Authentication.LoginLockoutStore>();
        services.AddSingleton(new Pos.Application.Common.Options.LoginLockoutOptions());
        services.AddScoped<Pos.Infrastructure.Authentication.IAuthenticationSessionScope, Pos.Infrastructure.Authentication.SqlServerAuthenticationSessionScope>();
        services.AddScoped<IAuthUserLookup, Pos.Infrastructure.Authentication.AuthUserLookup>();
        services.AddScoped<ICurrentUserPermissions, Pos.Infrastructure.Authentication.CurrentUserPermissions>();
        services.AddScoped<IUserSessionRevoker, Pos.Infrastructure.Authentication.UserSessionRevoker>();

        services.AddScoped<IProductRepository, ProductRepository>();
        services.AddScoped<ICategoryRepository, CategoryRepository>();
        services.AddScoped<IBranchRepository, BranchRepository>();
        services.AddScoped<IWarehouseRepository, WarehouseRepository>();
        services.AddScoped<IStockLevelRepository, StockLevelRepository>();
        services.AddScoped<IPurchaseOrderRepository, PurchaseOrderRepository>();
        services.AddScoped<IStockAdjustmentRepository, StockAdjustmentRepository>();
        services.AddScoped<IStockTransferRepository, StockTransferRepository>();
        services.AddScoped<ICashRegisterRepository, CashRegisterRepository>();
        services.AddScoped<ISaleRepository, SaleRepository>();
        services.AddScoped<IInventoryRepository, InventoryRepository>();
        services.AddScoped<IPaymentRepository, PaymentRepository>();
        services.AddScoped<ICustomerRepository, CustomerRepository>();
        services.AddScoped<IInvoiceRepository, InvoiceRepository>();
        services.AddScoped<IElectronicInvoicingService, DummyElectronicInvoicingService>();
        services.AddScoped<IPendingInvoicePlatformReader, Pos.Infrastructure.Persistence.PendingInvoicePlatformReader>();
        services.AddScoped<IOutboxPlatformReader, Pos.Infrastructure.Persistence.OutboxPlatformReader>();
        services.AddScoped<IOutboxLeaseClaimer, Pos.Infrastructure.Persistence.Outbox.SqlOutboxLeaseClaimer>();
        services.AddScoped<IAgentActionRecordRepository, AgentActionRecordRepository>();
        services.AddScoped<ISystemNotificationRepository, SystemNotificationRepository>();

        services.AddScoped<IPaymentGateway, DummyPaymentGateway>();
        services.AddScoped<IEventBus, DummyTestEventBus>();
        services.AddTransient<IIntegrationEventHandler<DummyTenantIntegrationEvent>, DummyTenantIntegrationEventHandler>();

        services.AddMemoryCache();
#pragma warning disable EXTEXP0018
        services.AddHybridCache();
#pragma warning restore EXTEXP0018

        services.AddApplicationServices();

        configureServices?.Invoke(services);

        var sp = services.BuildServiceProvider();

        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PosDbContext>();

            if (tenantId.HasValue && tenantId.Value != Guid.Empty)
            {
                var adminRole = db.Roles.FirstOrDefault(r => r.TenantId == tenantId.Value && r.Name == TenantRoles.TenantAdmin);
                if (adminRole == null)
                {
                    if (!seedRolesIfMissing)
                    {
                        throw new InvalidOperationException(
                            $"El tenant '{tenantId.Value}' no tiene aprovisionado el rol '{TenantRoles.TenantAdmin}' en BD y seedRolesIfMissing=false.");
                    }

                    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Pos.Infrastructure.Persistence.Seed.DefaultRoleSeeder>>();
                    var seeder = new Pos.Infrastructure.Persistence.Seed.DefaultRoleSeeder(db, logger, TimeProvider.System);
                    seeder.SeedRolesForTenantAsync(tenantId.Value).GetAwaiter().GetResult();
                    adminRole = db.Roles.First(r => r.TenantId == tenantId.Value && r.Name == TenantRoles.TenantAdmin);
                }

                var defaultEmail = new Email($"admin_{tenantId.Value.ToString()[..8]}@testtenant.com");
                var defaultUser = db.Users.FirstOrDefault(u => u.TenantId == tenantId.Value && u.Email == defaultEmail);
                if (defaultUser == null)
                {
                    defaultUser = User.Create(defaultEmail, new PasswordHash("hashedpass"), adminRole.Id, tenantId.Value, "Tenant", "Admin", TimeProvider.System);
                    db.Users.Add(defaultUser);
                    db.SaveChangesAsync().GetAwaiter().GetResult();
                }

                testUserService.UserId = defaultUser.Id;
                testUserService.UserEmail = defaultUser.Email.Value;
            }
            else
            {
                // SuperAdmin Context sincronizado con catálogo único canónico
                var superAdminRole = db.Roles.IgnoreQueryFilters().FirstOrDefault(r => r.Id == Role.SuperAdminRoleId);

                if (superAdminRole == null)
                {
                    superAdminRole = Role.CreatePlatformRole(
                        Role.SuperAdminRoleId,
                        PlatformScope.TenantId,
                        PlatformRoles.SuperAdmin,
                        "Super Admin Role",
                        SuperAdminRoleCatalog.Permissions,
                        TimeProvider.System);
                    db.Roles.Add(superAdminRole);
                    db.SaveChangesAsync().GetAwaiter().GetResult();
                }
                else
                {
                    superAdminRole.SyncSystemPermissions(SuperAdminRoleCatalog.Permissions);
                    db.SaveChangesAsync().GetAwaiter().GetResult();
                }

                var superAdminEmail = new Email("superadmin_platform@test.com");
                var superAdminUser = db.Users.IgnoreQueryFilters().FirstOrDefault(u => u.Email == superAdminEmail);
                if (superAdminUser == null)
                {
                    superAdminUser = User.Create(superAdminEmail, new PasswordHash("hashedpass"), Role.SuperAdminRoleId, null, "Super", "Admin", TimeProvider.System);
                    db.Users.Add(superAdminUser);
                    db.SaveChangesAsync().GetAwaiter().GetResult();
                }

                testUserService.UserId = superAdminUser.Id;
                testUserService.UserEmail = superAdminUser.Email.Value;
            }
        }

        return sp;
    }
}
