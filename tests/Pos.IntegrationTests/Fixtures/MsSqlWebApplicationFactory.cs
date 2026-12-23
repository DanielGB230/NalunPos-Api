using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Pos.Infrastructure.Persistence.Context;
using Pos.Infrastructure.Persistence.Interceptors;

namespace Pos.IntegrationTests.Fixtures;

/// <summary>
/// Fábrica HTTP de la API respaldada por SQL Server real (nunca InMemory).
/// </summary>
/// <remarks>
/// Reutiliza el esquema migrado por <see cref="MsSqlTestFixture"/> y sustituye únicamente el
/// proveedor de persistencia. A diferencia de <see cref="CustomWebApplicationFactory"/>, conserva
/// <c>IAuthenticationSessionScope</c> y <c>ILoginLockoutStore</c> reales para que la autenticación
/// y la autorización se ejerzan contra la base de datos, y eleva los límites de rate limiting para
/// que las pruebas exhaustivas de la matriz no agoten las cuotas.
/// </remarks>
public sealed class MsSqlWebApplicationFactory : WebApplicationFactory<Program>
{
    private readonly string _connectionString;
    private readonly bool _addDefaultOrigin;
    private readonly IInterceptor[] _commandInterceptors;

    public MsSqlWebApplicationFactory(
        string connectionString,
        bool addDefaultOrigin = true,
        params IInterceptor[] commandInterceptors)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _connectionString = connectionString;
        _addDefaultOrigin = addDefaultOrigin;
        _commandInterceptors = commandInterceptors ?? [];
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("Transport:RequireHttps", "false");
        builder.UseSetting("ConnectionStrings:DefaultConnection", _connectionString);
        builder.UseSetting("SuperAdminSettings:Email", "superadmin@test.com");
        builder.UseSetting("SuperAdminSettings:Password", "TestPassword123!");
        builder.UseSetting("SuperAdminSettings:FirstName", "Super");
        builder.UseSetting("SuperAdminSettings:LastName", "Admin");
        builder.UseSetting("JwtSettings:Secret", "SuperSecretEnterpriseJwtKey_LongEnoughFor256Bits_NalunPos2026!");
        builder.UseSetting("JwtSettings:Issuer", "NalunPosApi");
        builder.UseSetting("JwtSettings:Audience", "NalunPosClients");
        builder.UseSetting("CorsSettings:AllowedOrigins:0", "http://localhost:4200");
        AuthAudienceTestConfiguration.Apply(builder);
        builder.UseSetting("RateLimiting:AuthPolicy:PermitLimit", "1000");
        builder.UseSetting("RateLimiting:AuthPolicy:WindowMinutes", "1");
        builder.UseSetting("RateLimiting:AuthPolicy:QueueLimit", "0");
        builder.UseSetting("RateLimiting:RefreshPolicy:PermitLimit", "1000");
        builder.UseSetting("RateLimiting:RefreshPolicy:WindowMinutes", "1");
        builder.UseSetting("RateLimiting:RefreshPolicy:QueueLimit", "0");
        builder.UseSetting("RateLimiting:PosCheckoutPolicy:PermitLimit", "1000");
        builder.UseSetting("RateLimiting:PosCheckoutPolicy:WindowMinutes", "1");
        builder.UseSetting("RateLimiting:PosCheckoutPolicy:SegmentsPerWindow", "2");
        builder.UseSetting("RateLimiting:PosCheckoutPolicy:QueueLimit", "0");
        builder.UseSetting("RateLimiting:SensitiveOperationsPolicy:PermitLimit", "1000");
        builder.UseSetting("RateLimiting:SensitiveOperationsPolicy:WindowMinutes", "1");
        builder.UseSetting("RateLimiting:SensitiveOperationsPolicy:QueueLimit", "0");
        builder.UseSetting("RateLimiting:GlobalApiPolicy:PermitLimit", "10000");
        builder.UseSetting("RateLimiting:GlobalApiPolicy:WindowMinutes", "1");
        builder.UseSetting("RateLimiting:GlobalApiPolicy:QueueLimit", "0");

        builder.ConfigureAppConfiguration((_, config) =>
        {
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = _connectionString,
                ["SuperAdminSettings:Email"] = "superadmin@test.com",
                ["SuperAdminSettings:Password"] = "TestPassword123!",
                ["SuperAdminSettings:FirstName"] = "Super",
                ["SuperAdminSettings:LastName"] = "Admin",
                ["JwtSettings:Secret"] = "SuperSecretEnterpriseJwtKey_LongEnoughFor256Bits_NalunPos2026!",
                ["JwtSettings:Issuer"] = "NalunPosApi",
                ["JwtSettings:Audience"] = "NalunPosClients",
                ["CorsSettings:AllowedOrigins:0"] = "http://localhost:4200",
                ["RateLimiting:AuthPolicy:PermitLimit"] = "1000",
                ["RateLimiting:AuthPolicy:WindowMinutes"] = "1",
                ["RateLimiting:AuthPolicy:QueueLimit"] = "0",
                ["RateLimiting:RefreshPolicy:PermitLimit"] = "1000",
                ["RateLimiting:RefreshPolicy:WindowMinutes"] = "1",
                ["RateLimiting:RefreshPolicy:QueueLimit"] = "0",
                ["RateLimiting:PosCheckoutPolicy:PermitLimit"] = "1000",
                ["RateLimiting:PosCheckoutPolicy:WindowMinutes"] = "1",
                ["RateLimiting:PosCheckoutPolicy:SegmentsPerWindow"] = "2",
                ["RateLimiting:PosCheckoutPolicy:QueueLimit"] = "0",
                ["RateLimiting:SensitiveOperationsPolicy:PermitLimit"] = "1000",
                ["RateLimiting:SensitiveOperationsPolicy:WindowMinutes"] = "1",
                ["RateLimiting:SensitiveOperationsPolicy:QueueLimit"] = "0",
                ["RateLimiting:GlobalApiPolicy:PermitLimit"] = "10000",
                ["RateLimiting:GlobalApiPolicy:WindowMinutes"] = "1",
                ["RateLimiting:GlobalApiPolicy:QueueLimit"] = "0"
            });
        });

        builder.ConfigureTestServices(services =>
        {
            if (_addDefaultOrigin)
            {
                AuthAudienceTestConfiguration.AddDefaultOrigin(services);
            }

            var outboxDescriptor = services.FirstOrDefault(d =>
                d.ImplementationType == typeof(Pos.Api.BackgroundServices.OutboxProcessorBackgroundService));
            if (outboxDescriptor != null)
            {
                services.Remove(outboxDescriptor);
            }

            var reconciliationDescriptor = services.FirstOrDefault(d =>
                d.ImplementationType == typeof(Pos.Api.BackgroundServices.InvoiceReconciliationBackgroundService));
            if (reconciliationDescriptor != null)
            {
                services.Remove(reconciliationDescriptor);
            }

            services.RemoveAll<DbContextOptions<PosDbContext>>();
            services.RemoveAll<DbContextOptions>();
            var efConfigs = services
                .Where(d => d.ServiceType.IsGenericType &&
                            d.ServiceType.GetGenericTypeDefinition().FullName == "Microsoft.EntityFrameworkCore.Infrastructure.IDbContextOptionsConfiguration`1" &&
                            d.ServiceType.GetGenericArguments()[0] == typeof(PosDbContext))
                .ToList();
            foreach (var d in efConfigs)
            {
                services.Remove(d);
            }

            services.AddDbContext<PosDbContext>((provider, options) =>
            {
                options.UsePosSqlServer(_connectionString);
                options.AddPosSaveChangesInterceptors(provider);
                if (_commandInterceptors.Length > 0)
                {
                    options.AddInterceptors(_commandInterceptors);
                }
            });
        });
    }
}
