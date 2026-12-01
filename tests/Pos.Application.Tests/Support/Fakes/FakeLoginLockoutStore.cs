namespace Pos.Application.Tests.Support.Fakes;

using Pos.Application.Common.Authentication;
using Pos.Application.Common.Interfaces;

public sealed class FakeLoginLockoutStore : ILoginLockoutStore
{
    public List<(Guid UserId, Guid? TenantId, LoginLockoutPolicy Policy)> FailedAttempts { get; } = [];

    public List<Guid> Resets { get; } = [];

    public Task RegisterFailedAttemptAsync(
        Guid userId,
        Guid? tenantId,
        LoginLockoutPolicy policy,
        CancellationToken cancellationToken = default)
    {
        FailedAttempts.Add((userId, tenantId, policy));
        return Task.CompletedTask;
    }

    public Task ResetAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        Resets.Add(userId);
        return Task.CompletedTask;
    }
}
