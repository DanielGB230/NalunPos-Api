using Pos.Application.Platform.Tenants.Queries.GetTenantsSummary;
using Pos.Application.Tests.Support.Fakes;
using Pos.Domain.Entities;
using Pos.Domain.Enums;
using Xunit;

namespace Pos.Application.Tests.Platform.Tenants;

public class GetTenantsSummaryQueryHandlerTests
{
    private static readonly DateTime s_nowUtc = new(2026, 3, 20, 15, 30, 0, DateTimeKind.Utc);

    [Fact]
    public async Task HandleAsync_ShouldAggregateStatusesAndCurrentMonth()
    {
        // Arrange: reloj fijo en marzo de 2026.
        var repository = new FakeTenantRepository();
        var timeProvider = new FixedTimeProvider(s_nowUtc);

        Tenant february = CreateTenant("Febrero", "20100000001", new DateTime(2026, 2, 28, 23, 59, 0, DateTimeKind.Utc));
        Tenant marchPending = CreateTenant("Marzo Pendiente", "20100000002", new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc));
        Tenant marchActive = CreateTenant("Marzo Activo", "20100000004", new DateTime(2026, 3, 31, 23, 59, 59, DateTimeKind.Utc));
        marchActive.Activate(timeProvider);
        Tenant april = CreateTenant("Abril", "20100000003", new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc));

        repository.Tenants.AddRange([february, marchPending, marchActive, april]);

        var handler = new GetTenantsSummaryQueryHandler(repository, timeProvider);

        // Act
        var summary = await handler.HandleAsync(new GetTenantsSummaryQuery(), CancellationToken.None);

        // Assert: 4 total, 1 activo, 3 pendientes, 0 suspendidos y 2 creados en marzo.
        Assert.Equal(4, summary.Total);
        Assert.Equal(1, summary.Active);
        Assert.Equal(3, summary.PendingProvisioning);
        Assert.Equal(0, summary.Suspended);
        Assert.Equal(2, summary.CreatedThisMonth);
        Assert.Equal(TenantStatus.PendingProvisioning, february.Status);
    }

    [Fact]
    public async Task HandleAsync_EmptyDatabase_ShouldReturnZeros()
    {
        var handler = new GetTenantsSummaryQueryHandler(
            new FakeTenantRepository(),
            new FixedTimeProvider(s_nowUtc));

        var summary = await handler.HandleAsync(new GetTenantsSummaryQuery(), CancellationToken.None);

        Assert.Equal(0, summary.Total);
        Assert.Equal(0, summary.Active);
        Assert.Equal(0, summary.PendingProvisioning);
        Assert.Equal(0, summary.Suspended);
        Assert.Equal(0, summary.CreatedThisMonth);
    }

    private static Tenant CreateTenant(string name, string taxId, DateTime createdAtUtc)
    {
        return Tenant.Create(name, taxId, "USD", new FixedTimeProvider(createdAtUtc));
    }

    private sealed class FixedTimeProvider : TimeProvider
    {
        private readonly DateTimeOffset _utcNow;

        public FixedTimeProvider(DateTime utcNow)
        {
            _utcNow = new DateTimeOffset(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc));
        }

        public override DateTimeOffset GetUtcNow() => _utcNow;
    }
}
