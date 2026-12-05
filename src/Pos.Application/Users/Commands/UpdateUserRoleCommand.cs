using Pos.Application.Common.Attributes;
using Pos.Application.Common.Authorization;
using Pos.Application.Common.Interfaces;
using Pos.Application.Users.DTOs;
using Pos.Domain.Common;
using Pos.Domain.Entities;
using Pos.Domain.Exceptions;
using Pos.Domain.Interfaces;

namespace Pos.Application.Users.Commands;

[RequiresTenant]
[HasPermission(Permissions.Users.Update)]
public record UpdateUserRoleCommand(
    Guid Id,
    Guid RoleId
) : ICommand<Result<UserDto>>;

public class UpdateUserRoleCommandHandler : ICommandHandler<UpdateUserRoleCommand, Result<UserDto>>
{
    private readonly IUserRepository _userRepository;
    private readonly IRoleRepository _roleRepository;
    private readonly ICurrentTenantContext _tenantContext;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IRolePermissionGrantPolicy _grantPolicy;
    private readonly TimeProvider _timeProvider;

    public UpdateUserRoleCommandHandler(
        IUserRepository userRepository,
        IRoleRepository roleRepository,
        ICurrentTenantContext tenantContext,
        IUnitOfWork unitOfWork,
        IRolePermissionGrantPolicy grantPolicy,
        TimeProvider timeProvider)
    {
        _userRepository = userRepository ?? throw new ArgumentNullException(nameof(userRepository));
        _roleRepository = roleRepository ?? throw new ArgumentNullException(nameof(roleRepository));
        _tenantContext = tenantContext ?? throw new ArgumentNullException(nameof(tenantContext));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _grantPolicy = grantPolicy ?? throw new ArgumentNullException(nameof(grantPolicy));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task<Result<UserDto>> HandleAsync(UpdateUserRoleCommand request, CancellationToken cancellationToken)
    {
        Guid tenantId = _tenantContext.RequireTenantId();

        var user = await _userRepository.GetByIdAsync(request.Id, cancellationToken);
        if (user is null || user.TenantId != tenantId)
        {
            return Result.Fail<UserDto>(DomainError.NotFound("User.NotFound", $"No se encontró el usuario con el ID '{request.Id}'."));
        }

        var role = await _roleRepository.GetByIdAsync(request.RoleId, cancellationToken);
        if (role is null || role.TenantId != tenantId || role.Id == Role.SuperAdminRoleId)
        {
            return Result.Fail<UserDto>(DomainError.NotFound(
                "Role.NotFound",
                $"No se encontró el rol con el ID '{request.RoleId}' en el tenant actual."));
        }

        var grantError = await _grantPolicy.ValidateGrantAsync(role.Permissions.ToList(), cancellationToken);
        if (grantError is not null)
        {
            return Result.Fail<UserDto>(grantError);
        }

        // Protección del último TenantAdmin activo: degradarlo dejaría al tenant sin administrador.
        var tenantAdminRole = await _roleRepository.GetByNameAsync(TenantRoles.TenantAdmin, cancellationToken);
        if (tenantAdminRole is not null &&
            user.IsActive &&
            user.RoleId == tenantAdminRole.Id &&
            request.RoleId != tenantAdminRole.Id)
        {
            int activeTenantAdmins = await _userRepository.CountActiveByRoleAsync(
                tenantId,
                tenantAdminRole.Id,
                cancellationToken);

            if (activeTenantAdmins <= 1)
            {
                return Result.Fail<UserDto>(DomainError.Conflict(
                    "User.LastTenantAdmin",
                    "No se puede degradar al último TenantAdmin activo del tenant."));
            }
        }

        try
        {
            user.ChangeRole(request.RoleId, _timeProvider);
        }
        catch (DomainException ex)
        {
            return Result.Fail<UserDto>(DomainError.Validation("User.Invalid", ex.Message));
        }

        _userRepository.Update(user);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result.Ok(UserDto.FromEntity(user));
    }
}
