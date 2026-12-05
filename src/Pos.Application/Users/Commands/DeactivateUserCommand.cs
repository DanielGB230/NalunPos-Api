using Pos.Application.Common.Attributes;
using Pos.Application.Common.Authorization;
using Pos.Application.Common.Interfaces;
using Pos.Domain.Authentication;
using Pos.Domain.Common;
using Pos.Domain.Entities;
using Pos.Domain.Interfaces;

namespace Pos.Application.Users.Commands;

[RequiresTenant]
[HasPermission(Permissions.Users.Update)]
public record DeactivateUserCommand(Guid Id) : ICommand<Result<bool>>;

public class DeactivateUserCommandHandler : ICommandHandler<DeactivateUserCommand, Result<bool>>
{
    private readonly IUserRepository _userRepository;
    private readonly IRoleRepository _roleRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IUserSessionRevoker _userSessionRevoker;
    private readonly ITenantAdminConcurrencyGuard _tenantAdminGuard;
    private readonly TimeProvider _timeProvider;

    public DeactivateUserCommandHandler(
        IUserRepository userRepository,
        IRoleRepository roleRepository,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider,
        IUserSessionRevoker userSessionRevoker,
        ITenantAdminConcurrencyGuard tenantAdminGuard)
    {
        _userRepository = userRepository ?? throw new ArgumentNullException(nameof(userRepository));
        _roleRepository = roleRepository ?? throw new ArgumentNullException(nameof(roleRepository));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _userSessionRevoker = userSessionRevoker ?? throw new ArgumentNullException(nameof(userSessionRevoker));
        _tenantAdminGuard = tenantAdminGuard ?? throw new ArgumentNullException(nameof(tenantAdminGuard));
    }

    public async Task<Result<bool>> HandleAsync(DeactivateUserCommand request, CancellationToken cancellationToken)
    {
        var user = await _userRepository.GetByIdAsync(request.Id, cancellationToken);
        if (user == null)
        {
            return Result.Fail<bool>(DomainError.NotFound("User.NotFound", $"No se encontró el usuario con el ID '{request.Id}'."));
        }

        if (!user.IsActive)
        {
            return Result.Fail<bool>(DomainError.Conflict("User.AlreadyInactive", $"El usuario con ID '{request.Id}' ya se encuentra inactivo."));
        }

        // Protección del último TenantAdmin activo: desactivarlo dejaría al tenant sin administrador.
        Guid? tenantAdminRoleId = null;
        if (user.TenantId.HasValue)
        {
            var tenantAdminRole = await _roleRepository.GetByNameAsync(TenantRoles.TenantAdmin, cancellationToken);
            if (tenantAdminRole is not null && user.RoleId == tenantAdminRole.Id)
            {
                tenantAdminRoleId = tenantAdminRole.Id;
            }
        }

        if (tenantAdminRoleId.HasValue)
        {
            Guid tenantId = user.TenantId!.Value;

            // La comprobación y la escritura deben ejecutarse bajo el mismo bloqueo exclusivo
            // por tenant. Sin él, dos desactivaciones simultáneas leen el mismo conteo y ambas
            // confirman, dejando al tenant sin ningún administrador.
            await using ITenantAdminConcurrencyGuardScope guard =
                await _tenantAdminGuard.AcquireAsync(tenantId, cancellationToken);

            int activeTenantAdmins = await _userRepository.CountActiveByRoleAsync(
                tenantId,
                tenantAdminRoleId.Value,
                cancellationToken);

            if (activeTenantAdmins <= 1)
            {
                return Result.Fail<bool>(DomainError.Conflict(
                    "User.LastTenantAdmin",
                    "No se puede desactivar al último TenantAdmin activo del tenant."));
            }

            await DeactivateAndSaveAsync(user, cancellationToken);
            await guard.CommitAsync(cancellationToken);
        }
        else
        {
            await DeactivateAndSaveAsync(user, cancellationToken);
        }

        // La desactivación ya es efectiva: se revocan todas las sesiones del usuario.
        await _userSessionRevoker.RevokeAllAsync(
            user.Id,
            RefreshTokenRevocationReasons.UserDeactivated,
            cancellationToken);

        return Result.Ok(true);
    }

    private async Task DeactivateAndSaveAsync(User user, CancellationToken cancellationToken)
    {
        user.Deactivate(_timeProvider);
        _userRepository.Update(user);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
    }
}
