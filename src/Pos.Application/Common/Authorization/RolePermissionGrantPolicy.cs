using Pos.Application.Common.Interfaces;
using Pos.Application.Roles;
using Pos.Domain.Common;
using Pos.Domain.Interfaces;

namespace Pos.Application.Common.Authorization;

/// <summary>
/// Implementación fail-closed de <see cref="IRolePermissionGrantPolicy"/>.
/// </summary>
public sealed class RolePermissionGrantPolicy : IRolePermissionGrantPolicy
{
    private readonly ICurrentUserService _currentUserService;
    private readonly IUserRepository _userRepository;
    private readonly ICurrentUserPermissions _currentUserPermissions;

    public RolePermissionGrantPolicy(
        ICurrentUserService currentUserService,
        IUserRepository userRepository,
        ICurrentUserPermissions currentUserPermissions)
    {
        _currentUserService = currentUserService ?? throw new ArgumentNullException(nameof(currentUserService));
        _userRepository = userRepository ?? throw new ArgumentNullException(nameof(userRepository));
        _currentUserPermissions = currentUserPermissions ?? throw new ArgumentNullException(nameof(currentUserPermissions));
    }

    public async Task<DomainError?> ValidateGrantAsync(
        IReadOnlyCollection<string> permissions,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(permissions);

        var normalized = permissions
            .Where(permission => !string.IsNullOrWhiteSpace(permission))
            .Select(permission => permission.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();

        foreach (var permission in normalized)
        {
            if (!TenantPermissionCatalog.Contains(permission))
            {
                return DomainError.Validation(
                    RoleErrorCodes.PermissionNotAllowed,
                    $"El permiso '{permission}' no pertenece al catálogo cerrado de permisos de tenant.");
            }
        }

        if (normalized.Count == 0)
        {
            return null;
        }

        if (!_currentUserService.UserId.HasValue)
        {
            return DomainError.Unauthorized(
                "User.Unauthenticated",
                "No hay un usuario autenticado para validar la concesión de permisos.");
        }

        var actor = await _userRepository.GetByIdAsync(_currentUserService.UserId.Value, cancellationToken);
        if (actor is null || !actor.IsActive)
        {
            return DomainError.Unauthorized(
                "User.Invalid",
                "El usuario autenticado no existe o está inactivo.");
        }

        var actorPermissions = await _currentUserPermissions.GetPermissionsAsync(
            actor.TenantId,
            actor.RoleId,
            cancellationToken);

        var escalated = normalized
            .Where(permission => !actorPermissions.Contains(permission))
            .ToList();

        if (escalated.Count > 0)
        {
            return DomainError.Forbidden(
                RoleErrorCodes.PermissionEscalation,
                $"No puede conceder permisos que no posee: {string.Join(", ", escalated)}.");
        }

        return null;
    }
}
