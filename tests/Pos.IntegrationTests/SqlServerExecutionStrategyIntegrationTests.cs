using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Pos.Infrastructure;
using Pos.Infrastructure.Persistence.Context;
using Pos.IntegrationTests.Fixtures;
using Xunit;

namespace Pos.IntegrationTests;

/// <summary>
/// Guarda de configuración: el <see cref="PosDbContext"/> que registra la infraestructura
/// de producción debe usar la estrategia de reintentos de SQL Server. Las pruebas de
/// integración configuran el contexto con <c>UsePosSqlServer</c> (fuente única de verdad),
/// de modo que una transacción manual incompatible con reintentos falla también en CI.
/// </summary>
[Collection("IntegrationTests")]
public class SqlServerExecutionStrategyIntegrationTests
{
    private readonly MsSqlTestFixture _fixture;

    public SqlServerExecutionStrategyIntegrationTests(MsSqlTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public void PosDbContext_ResolvedByProductionInfrastructure_UsesSqlServerRetryingExecutionStrategy()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = _fixture.ConnectionString
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInfrastructureServices(configuration);

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var dbContext = scope.ServiceProvider.GetRequiredService<PosDbContext>();
        IExecutionStrategy strategy = dbContext.Database.CreateExecutionStrategy();

        Assert.Equal("SqlServerRetryingExecutionStrategy", strategy.GetType().Name);
        Assert.True(strategy.RetriesOnFailure);
    }
}
