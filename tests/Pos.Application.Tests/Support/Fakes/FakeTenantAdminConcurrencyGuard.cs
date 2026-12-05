namespace Pos.Application.Tests.Support.Fakes;

using Pos.Application.Common.Interfaces;

public sealed class FakeTenantAdminConcurrencyGuard : ITenantAdminConcurrencyGuard
{
    /// <summary>Número de veces que se adquirió el bloqueo exclusivo.</summary>
    public int AcquireCount { get; private set; }

    /// <summary>Número de veces que se confirmó el ámbito de exclusión.</summary>
    public int CommitCount { get; private set; }

    /// <summary>Tenants para los que se solicitó el bloqueo.</summary>
    public List<Guid> AcquiredTenantIds { get; } = [];

    public Task<ITenantAdminConcurrencyGuardScope> AcquireAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        AcquireCount++;
        AcquiredTenantIds.Add(tenantId);
        return Task.FromResult<ITenantAdminConcurrencyGuardScope>(new Scope(this));
    }

    private sealed class Scope : ITenantAdminConcurrencyGuardScope
    {
        private readonly FakeTenantAdminConcurrencyGuard _owner;

        public Scope(FakeTenantAdminConcurrencyGuard owner)
        {
            _owner = owner;
        }

        public Task CommitAsync(CancellationToken cancellationToken = default)
        {
            _owner.CommitCount++;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
