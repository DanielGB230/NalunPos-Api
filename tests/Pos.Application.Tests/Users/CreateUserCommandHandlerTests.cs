using Pos.Application.Tests.Support.Fakes;
using Pos.Application.Common.Authorization;
using Pos.Application.Common.Interfaces;
using Pos.Application.Roles;
using Pos.Application.Users.Commands;
using Pos.Domain.Common;
using Pos.Domain.Entities;
using Pos.Domain.Enums;
using Pos.Domain.Interfaces;
using Pos.Domain.ValueObjects;
using Xunit;

namespace Pos.Application.Tests.Users;

public class CreateUserCommandHandlerTests
{
    private readonly FakeUserRepository _userRepository = new();
    private readonly FakeRoleRepository _roleRepository = new();
    private readonly FakePasswordHasher _passwordHasher = new();
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly FakeAuthUserLookup _authUserLookup;
    private readonly FakeCurrentTenantContext _tenantContext = new();
    private readonly FakeRolePermissionGrantPolicy _grantPolicy = new();
    private readonly CreateUserCommandHandler _handler;

    public CreateUserCommandHandlerTests()
    {
        _tenantContext.TenantId = Guid.NewGuid();
        _authUserLookup = new FakeAuthUserLookup(_userRepository.Users);
        _handler = new CreateUserCommandHandler(
            _userRepository,
            _roleRepository,
            _passwordHasher,
            _unitOfWork,
            _authUserLookup,
            _tenantContext,
            _grantPolicy,
            TimeProvider.System);
    }

    [Fact]
    public async Task HandleAsync_WithUniqueEmail_ShouldCreateUserAndReturnSuccess()
    {
        // Arrange
        Guid tenantId = _tenantContext.RequireTenantId();
        var role = Role.Create(
            tenantId,
            "RolCajeroPrueba",
            "Rol de prueba",
            [Permissions.Customers.View],
            TimeProvider.System);
        _roleRepository.Roles.Add(role);

        var command = new CreateUserCommand(
            "Carlos",
            "Mendoza",
            "carlos.mendoza@nalunpos.com",
            "SecurePassword123!",
            role.Id,
            tenantId
        );

        // Act
        var result = await _handler.HandleAsync(command, CancellationToken.None);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Value);
        Assert.Equal("carlos.mendoza@nalunpos.com", result.Value.Email);
        Assert.Equal(tenantId, result.Value.TenantId);
        Assert.Single(_userRepository.Users);
        Assert.Equal(1, _unitOfWork.SaveChangesCount);
        Assert.Equal(1, _grantPolicy.CallCount);
    }

    [Fact]
    public async Task HandleAsync_WhenTenantIdInPayloadDiffersFromActiveTenant_ShouldReturnForbiddenAndNotCreateUser()
    {
        // Arrange
        Guid tenantId = _tenantContext.RequireTenantId();
        var role = Role.Create(tenantId, "RolCajeroPrueba", null, [Permissions.Customers.View], TimeProvider.System);
        _roleRepository.Roles.Add(role);

        var command = new CreateUserCommand(
            "Carlos",
            "Mendoza",
            "carlos.mendoza@nalunpos.com",
            "SecurePassword123!",
            role.Id,
            Guid.NewGuid());

        // Act
        var result = await _handler.HandleAsync(command, CancellationToken.None);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.Forbidden, result.Error.Type);
        Assert.Equal("User.TenantMismatch", result.Error.Code);
        Assert.Empty(_userRepository.Users);
        Assert.Equal(0, _unitOfWork.SaveChangesCount);
    }

    [Fact]
    public async Task HandleAsync_WhenRoleBelongsToAnotherTenant_ShouldReturnNotFoundAndNotCreateUser()
    {
        // Arrange
        var foreignRole = Role.Create(
            Guid.NewGuid(),
            "RolAjeno",
            null,
            [Permissions.Customers.View],
            TimeProvider.System);
        _roleRepository.Roles.Add(foreignRole);

        var command = new CreateUserCommand(
            "Carlos",
            "Mendoza",
            "carlos.mendoza@nalunpos.com",
            "SecurePassword123!",
            foreignRole.Id,
            null);

        // Act
        var result = await _handler.HandleAsync(command, CancellationToken.None);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.NotFound, result.Error.Type);
        Assert.Equal("Role.NotFound", result.Error.Code);
        Assert.Empty(_userRepository.Users);
    }

    [Fact]
    public async Task HandleAsync_WhenRoleIsSuperAdmin_ShouldReturnNotFoundAndNotCreateUser()
    {
        // Arrange
        _roleRepository.Roles.Add(Role.CreatePlatformRole(
            Role.SuperAdminRoleId,
            PlatformScope.TenantId,
            PlatformRoles.SuperAdmin,
            TimeProvider.System));

        var command = new CreateUserCommand(
            "Carlos",
            "Mendoza",
            "carlos.mendoza@nalunpos.com",
            "SecurePassword123!",
            Role.SuperAdminRoleId,
            null);

        // Act
        var result = await _handler.HandleAsync(command, CancellationToken.None);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.NotFound, result.Error.Type);
        Assert.Equal("Role.NotFound", result.Error.Code);
        Assert.Empty(_userRepository.Users);
    }

    [Fact]
    public async Task HandleAsync_WhenGrantPolicyRejects_ShouldReturnFailureAndNotCreateUser()
    {
        // Arrange
        Guid tenantId = _tenantContext.RequireTenantId();
        var role = Role.Create(
            tenantId,
            "RolConPermisosAltos",
            null,
            [Permissions.Users.Update],
            TimeProvider.System);
        _roleRepository.Roles.Add(role);
        _grantPolicy.ErrorToReturn = DomainError.Forbidden(
            RoleErrorCodes.PermissionEscalation,
            "No puede conceder permisos que no posee.");

        var command = new CreateUserCommand(
            "Carlos",
            "Mendoza",
            "carlos.mendoza@nalunpos.com",
            "SecurePassword123!",
            role.Id,
            null);

        // Act
        var result = await _handler.HandleAsync(command, CancellationToken.None);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.Forbidden, result.Error.Type);
        Assert.Equal(RoleErrorCodes.PermissionEscalation, result.Error.Code);
        Assert.Empty(_userRepository.Users);
        Assert.Equal(0, _unitOfWork.SaveChangesCount);
    }

    [Fact]
    public async Task HandleAsync_WhenEmailAlreadyExists_ShouldReturnConflictResult()
    {
        // Arrange
        Guid tenantId = _tenantContext.RequireTenantId();
        var role = Role.Create(tenantId, "RolCajeroPrueba", null, [Permissions.Customers.View], TimeProvider.System);
        _roleRepository.Roles.Add(role);

        var existingUser = User.Create(
            new Email("existente@nalunpos.com"),
            new PasswordHash("hashedPassword"),
            role.Id,
            tenantId,
            "Maria",
            "Perez",
            TimeProvider.System
        );
        _userRepository.Users.Add(existingUser);

        var command = new CreateUserCommand(
            "Juan",
            "Perez",
            "existente@nalunpos.com",
            "Password123!",
            role.Id,
            null
        );

        // Act
        var result = await _handler.HandleAsync(command, CancellationToken.None);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.Conflict, result.Error.Type);
        Assert.Equal("User.AlreadyExists", result.Error.Code);
        Assert.Single(_userRepository.Users); // No se agregó el nuevo
        Assert.Equal(0, _unitOfWork.SaveChangesCount);
    }

}
