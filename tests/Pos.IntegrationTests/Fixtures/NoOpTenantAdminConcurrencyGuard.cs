using Pos.Application.Common.Interfaces;

namespace Pos.IntegrationTests.Fixtures;

/// <summary>
/// Guard de último TenantAdmin para pruebas con el proveedor InMemory.
/// </summary>
/// <remarks>
/// El proveedor InMemory no soporta <c>sp_getapplock</c> ni transacciones entre conexiones.
/// La exclusión mutua real se verifica contra SQL Server en
/// <c>TenantAdminLastAdminConcurrencySqlServerIntegrationTests</c>; en las pruebas HTTP
/// secuenciales con InMemory el guard es un no-op.
/// </remarks>
public sealed class NoOpTenantAdminConcurrencyGuard : ITenantAdminConcurrencyGuard
{
    public Task<ITenantAdminConcurrencyGuardScope> AcquireAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default)
        => Task.FromResult<ITenantAdminConcurrencyGuardScope>(NoOpScope.Instance);

    private sealed class NoOpScope : ITenantAdminConcurrencyGuardScope
    {
        public static readonly NoOpScope Instance = new();

        public Task CommitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
