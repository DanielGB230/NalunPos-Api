using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Pos.Application.AI.Abstractions;
using Pos.Application.Common.Interfaces;
using Pos.Domain.Interfaces;
using Pos.Infrastructure.AiOrchestration.Adapters;
using Pos.Infrastructure.Authentication;
using Pos.Infrastructure.Caching;
using Pos.Infrastructure.EventBus;
using Pos.Infrastructure.ExternalServices.Dummy;
using Pos.Infrastructure.Multitenancy;
using Pos.Infrastructure.Notifications.Dummy;
using Pos.Infrastructure.Persistence;
using Pos.Infrastructure.Persistence.Context;
using Pos.Infrastructure.Persistence.Interceptors;
using Pos.Infrastructure.Persistence.Repositories;
using Pos.Infrastructure.Persistence.Seed;
using Pos.Infrastructure.Persistence.Sequences;

namespace Pos.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructureServices(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        string? connectionString = configuration.GetConnectionString("DefaultConnection");

        services.TryAddSingleton(TimeProvider.System);

        // ── HTTP / Multitenancy ───────────────────────────────────────────────
        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentTenantContext, CurrentTenantContext>();
        services.AddScoped<ITenantSetter>(sp => (CurrentTenantContext)sp.GetRequiredService<ICurrentTenantContext>());

        // ── Interceptores EF Core (Scoped: un ciclo de vida por request) ─────
        services.AddScoped<AuditSaveChangesInterceptor>();
        services.AddScoped<InsertOutboxMessagesInterceptor>();
        services.AddScoped<TenantSaveChangesInterceptor>();
        services.AddScoped<TenantSessionContextInterceptor>();

        // ── PosDbContext ──────────────────────────────────────────────────────
        // El overload (IServiceProvider, DbContextOptionsBuilder) permite resolver
        // servicios Scoped en el factory y construir el contexto correctamente.
        //
        // Diseño deliberado: el TenantId se extrae AQUÍ (como Guid?), no dentro
        // del DbContext. Esto desacopla PosDbContext de ICurrentTenantContext
        // (y por ende de IHttpContextAccessor), mejorando la testabilidad.
        services.AddDbContext<PosDbContext>((provider, options) =>
        {
            if (!string.IsNullOrWhiteSpace(connectionString))
            {
                options.UsePosSqlServer(connectionString);
            }
            options.AddPosSaveChangesInterceptors(provider);
        });

        // Factory override para inyectar el currentTenantId en cada instancia de PosDbContext.
        // Se sobreescribe el registro de AddDbContext para que el proveedor resuelva
        // ICurrentTenantContext y lo convierta a Guid? antes de construir el contexto.
        services.AddScoped<PosDbContext>(provider =>
        {
            var options = provider.GetRequiredService<DbContextOptions<PosDbContext>>();
            var sessionContextInterceptor = provider.GetRequiredService<TenantSessionContextInterceptor>();
            var tenantContext = provider.GetService<ICurrentTenantContext>();

            // Extracción del TenantId: desacopla PosDbContext de la infraestructura HTTP
            Guid? currentTenantId = tenantContext?.TenantId;

            return new PosDbContext(options, sessionContextInterceptor: sessionContextInterceptor, currentTenantId: currentTenantId);
        });

        // ── Repositorios y UnitOfWork ─────────────────────────────────────────
        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped<ITransactionManager, EfTransactionManager>();
        services.AddScoped<ISkuGenerator, SqlServerSkuGenerator>();
        services.AddScoped<IInitialStockProvisioner, Pos.Infrastructure.Persistence.Services.InitialStockProvisioner>();
        services.AddScoped<ITenantAdminConcurrencyGuard, SqlServerTenantAdminConcurrencyGuard>();

        services.AddScoped<ITenantRepository, TenantRepository>();
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<ICategoryRepository, CategoryRepository>();
        services.AddScoped<IProductRepository, ProductRepository>();
        services.AddScoped<ISupplierRepository, SupplierRepository>();
        services.AddScoped<IInventoryRepository, InventoryRepository>();
        services.AddScoped<ICustomerRepository, CustomerRepository>();
        services.AddScoped<ICashRegisterRepository, CashRegisterRepository>();
        services.AddScoped<ISaleRepository, SaleRepository>();
        services.AddScoped<IPurchaseOrderRepository, PurchaseOrderRepository>();
        services.AddScoped<IWarehouseRepository, WarehouseRepository>();
        services.AddScoped<IStockLevelRepository, StockLevelRepository>();
        services.AddScoped<IStockAdjustmentRepository, StockAdjustmentRepository>();
        services.AddScoped<IStockTransferRepository, StockTransferRepository>();
        services.AddScoped<IPaymentRepository, PaymentRepository>();
        services.AddScoped<IInvoiceRepository, InvoiceRepository>();
        services.AddScoped<IRoleRepository, RoleRepository>();
        services.AddScoped<IAuditLogRepository, AuditLogRepository>();
        services.AddScoped<IBranchRepository, BranchRepository>();
        services.AddScoped<IPosDeviceRepository, PosDeviceRepository>();
        services.AddScoped<ISystemNotificationRepository, SystemNotificationRepository>();
        services.AddScoped<IAgentActionRecordRepository, AgentActionRecordRepository>();

        // ── Seguridad y Autenticación ─────────────────────────────────────────
#pragma warning disable EXTEXP0018
        services.AddHybridCache();
#pragma warning restore EXTEXP0018

        // PasswordHasher es stateless y thread-safe: singleton para compartir el hash
        // ficticio precalculado de IDummyPasswordHash sin recalcularlo por petición.
        services.TryAddSingleton<IPasswordHasher, PasswordHasher>();
        services.TryAddSingleton<IDummyPasswordHash, DummyPasswordHash>();
        services.AddScoped<ILoginLockoutStore, LoginLockoutStore>();
        services.AddScoped<ITokenGenerator, JwtTokenGenerator>();
        services.AddScoped<ICurrentUserService, CurrentUserService>();
        services.AddScoped<IAuthenticationSessionScope, SqlServerAuthenticationSessionScope>();
        services.AddScoped<IAuthUserLookup, AuthUserLookup>();
        services.AddScoped<IPendingInvoicePlatformReader, Pos.Infrastructure.Persistence.PendingInvoicePlatformReader>();
        services.AddScoped<IOutboxPlatformReader, Pos.Infrastructure.Persistence.OutboxPlatformReader>();
        services.AddScoped<IOutboxLeaseClaimer, Pos.Infrastructure.Persistence.Outbox.SqlOutboxLeaseClaimer>();
        services.AddScoped<Pos.Application.Common.Authorization.ICurrentUserPermissions, CurrentUserPermissions>();
        services.AddScoped<ITenantStatusReader, TenantStatusReader>();
        services.AddScoped<ITenantStatusCacheInvalidator, TenantStatusCacheInvalidator>();

        // ── Refresh Token (F1.G) ──────────────────────────────────────────────
        services.AddScoped<IRefreshTokenGenerator, RefreshTokenGenerator>();
        services.AddScoped<IRefreshTokenStore, RefreshTokenStore>();
        services.AddScoped<IRefreshTokenPurger, RefreshTokenPurger>();
        services.AddScoped<IUserSessionRevoker, UserSessionRevoker>();
        services.AddScoped<ICurrentUserClaims, HttpContextCurrentUserClaims>();

        // ── Seeders ───────────────────────────────────────────────────────────
        services.AddScoped<SuperAdminSeeder>();
        services.AddScoped<Pos.Infrastructure.Persistence.Seed.DefaultRoleSeeder>();

        // ── Event Bus y ACL de servicios externos ─────────────────────────────
        services.AddSingleton<IEventBus, LoggingEventBus>();
        services.AddScoped<IPaymentGateway, DummyPaymentGateway>();
        services.AddScoped<IElectronicInvoicingService, DummyElectronicInvoicingService>();
        services.AddScoped<IPushNotificationService, DummyPushNotificationService>();
        services.AddScoped<IDemandForecastCapability, DummyDemandForecastAdapter>();

        return services;
    }
}
