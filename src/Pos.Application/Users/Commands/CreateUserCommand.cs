using Pos.Application.Common.Attributes;
using Pos.Application.Common.Authorization;
using Pos.Application.Common.Interfaces;
using Pos.Application.Users.DTOs;
using Pos.Domain.Common;
using Pos.Domain.Entities;
using Pos.Domain.Exceptions;
using Pos.Domain.Interfaces;
using Pos.Domain.ValueObjects;

namespace Pos.Application.Users.Commands;

[RequiresTenant]
[HasPermission(Permissions.Users.Create)]
public record CreateUserCommand(
    string FirstName,
    string LastName,
    string Email,
    string Password,
    Guid RoleId,
    Guid? TenantId
) : ICommand<Result<UserDto>>;



public class CreateUserCommandHandler : ICommandHandler<CreateUserCommand, Result<UserDto>>
{
    private readonly IUserRepository _userRepository;
    private readonly IRoleRepository _roleRepository;
    private readonly IPasswordHasher _passwordHasher;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuthUserLookup _authUserLookup;
    private readonly ICurrentTenantContext _currentTenantContext;
    private readonly IRolePermissionGrantPolicy _grantPolicy;
    private readonly TimeProvider _timeProvider;

    public CreateUserCommandHandler(
        IUserRepository userRepository,
        IRoleRepository roleRepository,
        IPasswordHasher passwordHasher,
        IUnitOfWork unitOfWork,
        IAuthUserLookup authUserLookup,
        ICurrentTenantContext currentTenantContext,
        IRolePermissionGrantPolicy grantPolicy,
        TimeProvider timeProvider)
    {
        _userRepository = userRepository ?? throw new ArgumentNullException(nameof(userRepository));
        _roleRepository = roleRepository ?? throw new ArgumentNullException(nameof(roleRepository));
        _passwordHasher = passwordHasher ?? throw new ArgumentNullException(nameof(passwordHasher));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _authUserLookup = authUserLookup ?? throw new ArgumentNullException(nameof(authUserLookup));
        _currentTenantContext = currentTenantContext ?? throw new ArgumentNullException(nameof(currentTenantContext));
        _grantPolicy = grantPolicy ?? throw new ArgumentNullException(nameof(grantPolicy));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task<Result<UserDto>> HandleAsync(CreateUserCommand request, CancellationToken cancellationToken)
    {
        Guid tenantId = _currentTenantContext.RequireTenantId();

        // El tenant nunca se toma del cuerpo: si el cliente envía otro, se rechaza.
        // Esto impide escrituras cruzadas entre tenants por manipulación del payload.
        if (request.TenantId.HasValue && request.TenantId.Value != tenantId)
        {
            return Result.Fail<UserDto>(DomainError.Forbidden(
                "User.TenantMismatch",
                "No puede crear usuarios en un tenant distinto al tenant activo."));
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

        bool emailExists = await _authUserLookup.ExistsByEmailAsync(request.Email, null, cancellationToken);
        if (emailExists)
        {
            return Result.Fail<UserDto>(DomainError.Conflict("User.AlreadyExists", $"Ya existe un usuario registrado con el correo '{request.Email}'."));
        }

        string passwordHash = _passwordHasher.HashPassword(request.Password);

        User user;
        try
        {
            user = User.Create(
                new Email(request.Email),
                new PasswordHash(passwordHash),
                request.RoleId,
                tenantId,
                request.FirstName,
                request.LastName,
                _timeProvider);
        }
        catch (DomainException ex)
        {
            return Result.Fail<UserDto>(DomainError.Validation("User.Invalid", ex.Message));
        }

        await _userRepository.AddAsync(user, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result.Ok(UserDto.FromEntity(user));
    }
}
