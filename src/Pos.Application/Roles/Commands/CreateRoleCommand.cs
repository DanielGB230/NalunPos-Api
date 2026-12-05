using Pos.Application.Common.Attributes;
using Pos.Application.Common.Authorization;
using Pos.Application.Common.Interfaces;
using Pos.Application.Roles.DTOs;
using Pos.Domain.Common;
using Pos.Domain.Entities;
using Pos.Domain.Exceptions;
using Pos.Domain.Interfaces;

namespace Pos.Application.Roles.Commands;

[RequiresTenant]
[HasPermission(Pos.Application.Common.Authorization.Permissions.Roles.Create)]
public record CreateRoleCommand(
    string Name,
    string? Description = null,
    List<string>? Permissions = null
) : ICommand<Result<RoleDto>>;

public class CreateRoleCommandHandler : ICommandHandler<CreateRoleCommand, Result<RoleDto>>
{
    private readonly IRoleRepository _roleRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ICurrentTenantContext _currentTenantContext;
    private readonly IRolePermissionGrantPolicy _grantPolicy;
    private readonly TimeProvider _timeProvider;

    public CreateRoleCommandHandler(
        IRoleRepository roleRepository,
        IUnitOfWork unitOfWork,
        ICurrentTenantContext currentTenantContext,
        IRolePermissionGrantPolicy grantPolicy,
        TimeProvider timeProvider)
    {
        _roleRepository = roleRepository ?? throw new ArgumentNullException(nameof(roleRepository));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _currentTenantContext = currentTenantContext ?? throw new ArgumentNullException(nameof(currentTenantContext));
        _grantPolicy = grantPolicy ?? throw new ArgumentNullException(nameof(grantPolicy));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task<Result<RoleDto>> HandleAsync(CreateRoleCommand request, CancellationToken cancellationToken)
    {
        if (RoleNames.IsReserved(request.Name))
        {
            return Result.Fail<RoleDto>(DomainError.Validation(
                RoleErrorCodes.NameReserved,
                $"El nombre de rol '{request.Name.Trim()}' está reservado para roles del sistema y no puede ser utilizado."));
        }

        var requestedPermissions = (request.Permissions ?? [])
            .Where(permission => !string.IsNullOrWhiteSpace(permission))
            .Select(permission => permission.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var grantError = await _grantPolicy.ValidateGrantAsync(requestedPermissions, cancellationToken);
        if (grantError is not null)
        {
            return Result.Fail<RoleDto>(grantError);
        }

        bool nameExists = await _roleRepository.ExistsByNameAsync(request.Name, null, cancellationToken);
        if (nameExists)
        {
            return Result.Fail<RoleDto>(DomainError.Conflict(RoleErrorCodes.AlreadyExists, $"Ya existe un rol con el nombre '{request.Name}'."));
        }

        Guid tenantId = _currentTenantContext.RequireTenantId();

        Role role;
        try
        {
            role = Role.Create(tenantId, request.Name, request.Description, requestedPermissions, _timeProvider);
        }
        catch (DomainException ex)
        {
            return Result.Fail<RoleDto>(DomainError.Validation(RoleErrorCodes.Invalid, ex.Message));
        }

        await _roleRepository.AddAsync(role, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result.Ok(RoleDto.FromEntity(role));
    }
}
