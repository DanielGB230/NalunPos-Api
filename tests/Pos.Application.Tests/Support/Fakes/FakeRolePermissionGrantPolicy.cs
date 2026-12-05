namespace Pos.Application.Tests.Support.Fakes;

using Pos.Application.Common.Authorization;
using Pos.Domain.Common;

public sealed class FakeRolePermissionGrantPolicy : IRolePermissionGrantPolicy
{
    /// <summary>Error configurable que devuelve la política. <c>null</c> significa concesión válida.</summary>
    public DomainError? ErrorToReturn { get; set; }

    /// <summary>Último conjunto de permisos evaluado.</summary>
    public List<string> LastPermissions { get; } = [];

    /// <summary>Número de invocaciones a la política.</summary>
    public int CallCount { get; private set; }

    public Task<DomainError?> ValidateGrantAsync(
        IReadOnlyCollection<string> permissions,
        CancellationToken cancellationToken = default)
    {
        CallCount++;
        LastPermissions.Clear();
        LastPermissions.AddRange(permissions);
        return Task.FromResult(ErrorToReturn);
    }
}
