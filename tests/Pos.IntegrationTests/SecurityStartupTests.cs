namespace Pos.IntegrationTests;

using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Pos.Infrastructure.Persistence.Seed;
using Pos.IntegrationTests.Fixtures;
using Xunit;

[Collection("IntegrationTests")]
public class SecurityStartupTests
{
    private static WebApplicationFactory<Program> CreateBaseFactory(Action<IWebHostBuilder>? configure = null)
    {
        return new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.UseSetting("ConnectionStrings:DefaultConnection", "");
                builder.UseSetting("SuperAdminSettings:Email", "admin@enterprise.com");
                builder.UseSetting("SuperAdminSettings:Password", "SuperSecurePassword123!");
                builder.UseSetting("SuperAdminSettings:FirstName", "Super");
                builder.UseSetting("SuperAdminSettings:LastName", "Admin");
                builder.UseSetting("JwtSettings:Secret", "SuperSecretEnterpriseJwtKey_LongEnoughFor256Bits_NalunPos2026!");
                builder.UseSetting("JwtSettings:Issuer", "NalunPosApi");
                builder.UseSetting("JwtSettings:Audience", "NalunPosClients");
                builder.UseSetting("CorsSettings:AllowedOrigins:0", "http://localhost:4200");
                AuthAudienceTestConfiguration.Apply(builder);

                configure?.Invoke(builder);
            });
    }

    [Fact]
    public void App_FailsToStart_WhenSuperAdminPasswordIsMissing()
    {
        using var factory = CreateBaseFactory(builder =>
        {
            builder.UseSetting("SuperAdminSettings:Password", "");
        });

        Action act = () => _ = factory.CreateClient();

        act.Should().Throw<Exception>()
            .Where(ex => ex.ToString().Contains("SuperAdmin") ||
                         ex.ToString().Contains("OptionsValidationException"));
    }

    [Fact]
    public void App_FailsToStart_WhenJwtSettingsAreInvalid()
    {
        using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.UseSetting("ConnectionStrings:DefaultConnection", "");
                builder.UseSetting("SuperAdminSettings:Email", "admin@enterprise.com");
                builder.UseSetting("SuperAdminSettings:Password", "SuperSecurePassword123!");
                builder.UseSetting("CorsSettings:AllowedOrigins:0", "http://localhost:4200");
                AuthAudienceTestConfiguration.Apply(builder);
                // Sin JwtSettings configurado
            });

        Action act = () => _ = factory.CreateClient();

        act.Should().Throw<Exception>()
            .Where(ex => ex.ToString().Contains("JwtSettings") ||
                         ex.ToString().Contains("Secret"));
    }

    [Fact]
    public void App_FailsToStart_WhenCorsSettingsAreMissing()
    {
        using var factory = CreateBaseFactory(builder =>
        {
            builder.UseSetting("CorsSettings:AllowedOrigins:0", "");
            AuthAudienceTestConfiguration.Apply(builder);
            builder.UseSetting("CorsSettings:AllowedOrigins:1", "");
        });

        Action act = () => _ = factory.CreateClient();

        act.Should().Throw<Exception>()
            .Where(ex => ex.ToString().Contains("CorsSettings:AllowedOrigins"));
    }

    [Fact]
    public void App_FailsToStart_WhenCorsIsInvalidAndDatabaseIsUnreachable_FailsOnOptionsFirst()
    {
        // Orden de fail-fast (ADR 0035): IStartupValidator.Validate() se ejecuta antes de
        // InitializeDatabaseAsync(), así que un origen CORS inválido debe fallar como
        // OptionsValidationException y no como error de conexión a SQL Server.
        const string unreachableConnection =
            "Server=127.0.0.1,65535;Database=NalunPos_OrderingTests;User Id=sa;Password=Your_password123!;TrustServerCertificate=True;Connect Timeout=1;";

        using var factory = CreateBaseFactory(builder =>
        {
            builder.UseSetting("ConnectionStrings:DefaultConnection", unreachableConnection);
            builder.UseSetting("CorsSettings:AllowedOrigins:0", "http://localhost:4200/");
            AuthAudienceTestConfiguration.Apply(builder);
        });

        Action act = () => _ = factory.CreateClient();

        Exception exception = act.Should().Throw<Exception>().Which;
        string text = exception.ToString();

        text.Should().Contain("CorsSettings:AllowedOrigins");
        text.Should().Contain("http://localhost:4200/");
        text.Should().NotContain("127.0.0.1,65535");
        text.Should().NotContain("Microsoft.Data.SqlClient");
    }

    [Fact]
    public void App_FailsToStart_WhenOutboxSettingsAreInvalid()
    {
        using var factory = CreateBaseFactory(builder =>
        {
            builder.UseSetting("OutboxSettings:BatchSize", "-5");
        });

        Action act = () => _ = factory.CreateClient();

        act.Should().Throw<Exception>()
            .Where(ex => ex.ToString().Contains("OutboxSettings") ||
                         ex.ToString().Contains("OptionsValidationException") ||
                         ex.ToString().Contains("BatchSize"));
    }

    [Fact]
    public void App_FailsToStart_WhenInvoiceReconciliationSettingsAreInvalid()
    {
        using var factory = CreateBaseFactory(builder =>
        {
            builder.UseSetting("InvoiceReconciliation:IntervalSeconds", "0");
        });

        Action act = () => _ = factory.CreateClient();

        act.Should().Throw<Exception>()
            .Where(ex => ex.ToString().Contains("InvoiceReconciliation") ||
                         ex.ToString().Contains("OptionsValidationException") ||
                         ex.ToString().Contains("IntervalSeconds"));
    }

    [Fact]
    public void App_FailsToStart_WhenLoginLockoutPolicyIsInconsistent()
    {
        using var factory = CreateBaseFactory(builder =>
        {
            builder.UseSetting("LoginLockout:BaseLockoutSeconds", "10");
            builder.UseSetting("LoginLockout:MaxLockoutSeconds", "5");
        });

        Action act = () => _ = factory.CreateClient();

        act.Should().Throw<Exception>()
            .Where(ex => ex.ToString().Contains("LoginLockout") ||
                         ex.ToString().Contains("MaxLockoutSeconds") ||
                         ex.ToString().Contains("OptionsValidationException"));
    }

    [Fact]
    public void App_FailsToStart_WhenDatabaseInitializationFails()
    {
        using var factory = CreateBaseFactory(builder =>
        {
            builder.ConfigureTestServices(services =>
            {
                services.AddScoped<SuperAdminSeeder>(sp =>
                    throw new InvalidOperationException("Fallo simulado en DatabaseInitializer"));
            });
        });

        Action act = () => _ = factory.CreateClient();

        act.Should().Throw<Exception>()
            .Where(ex => ex.ToString().Contains("Fallo simulado en DatabaseInitializer"));
    }
}
