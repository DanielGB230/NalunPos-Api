using Pos.Application.Common.Authorization;
using Pos.Application.Common.Interfaces;
using Pos.Application.Roles;
using Pos.Application.Tests.Support.Fakes;
using Pos.Application.Users.Commands;
using Pos.Domain.Common;
using Pos.Domain.Entities;
using Pos.Domain.ValueObjects;
using Xunit;

namespace Pos.Application.Tests.Users;

public class UpdateUserRoleCommandHandlerTests
{
    private readonly FakeUserRepository _userRepository = new();
    private readonly FakeRoleRepository _roleRepository = new();
    private readonly FakeCurrentTenantContext _tenantContext = new();
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly FakeRolePermissionGrantPolicy _grantPolicy = new();
    private readonly FakeTenantAdminConcurrencyGuard _guard = new();
    private readonly UpdateUserRoleCommandHandler _handler;

    public UpdateUserRoleCommandHandlerTests()
    {
        _tenantContext.TenantId = Guid.NewGuid();
        _handler = new UpdateUserRoleCommandHandler(
            _userRepository,
            _roleRepository,
            _tenantContext,
            _unitOfWork,
            _grantPolicy,
            _guard,
            TimeProvider.System);
    }

    [Fact]
    public async Task HandleAsync_WithValidRoleInSameTenant_ShouldUpdateRoleAndReturnSuccess()
    {
        // Arrange
        Guid tenantId = _tenantContext.RequireTenantId();
        var user = User.Create(
            new Email("usuario.role@nalunpos.com"),
            new PasswordHash("hashedPassword"),
            Guid.NewGuid(),
            tenantId,
            "Pedro",
            "Gomez",
            TimeProvider.System);
        _userRepository.Users.Add(user);

        var newRole = Role.Create(tenantId, "SupervisorDeCaja", "Rol válido del tenant", TimeProvider.System);
        _roleRepository.Roles.Add(newRole);

        var command = new UpdateUserRoleCommand(user.Id, newRole.Id);

        // Act
        var result = await _handler.HandleAsync(command, CancellationToken.None);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Value);
        Assert.Equal(newRole.Id, result.Value.RoleId);
        Assert.Equal(tenantId, user.TenantId);
        Assert.Equal(1, _unitOfWork.SaveChangesCount);
        Assert.Equal(0, _guard.AcquireCount);
    }

    [Fact]
    public async Task HandleAsync_WhenUserDoesNotExist_ShouldReturnNotFoundResult()
    {
        // Arrange
        var command = new UpdateUserRoleCommand(Guid.NewGuid(), Guid.NewGuid());

        // Act
        var result = await _handler.HandleAsync(command, CancellationToken.None);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.NotFound, result.Error.Type);
        Assert.Equal("User.NotFound", result.Error.Code);
        Assert.Equal(0, _unitOfWork.SaveChangesCount);
    }

    [Fact]
    public async Task HandleAsync_WhenRoleBelongsToAnotherTenant_ShouldReturnNotFoundAndNotModifyUser()
    {
        // Arrange
        Guid currentTenantId = _tenantContext.RequireTenantId();
        Guid otherTenantId = Guid.NewGuid();
        Guid originalRoleId = Guid.NewGuid();

        var user = User.Create(
            new Email("usuario@tenant1.com"),
            new PasswordHash("hashedPassword"),
            originalRoleId,
            currentTenantId,
            "Ana",
            "Lopez",
            TimeProvider.System);
        _userRepository.Users.Add(user);

        var foreignRole = Role.Create(otherTenantId, "RolDeOtroTenant", "No debe asignarse", TimeProvider.System);
        _roleRepository.Roles.Add(foreignRole);

        var command = new UpdateUserRoleCommand(user.Id, foreignRole.Id);

        // Act
        var result = await _handler.HandleAsync(command, CancellationToken.None);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.NotFound, result.Error.Type);
        Assert.Equal("Role.NotFound", result.Error.Code);
        Assert.Equal(originalRoleId, user.RoleId);
        Assert.Equal(0, _unitOfWork.SaveChangesCount);
    }

    [Fact]
    public async Task HandleAsync_WhenRoleDoesNotExist_ShouldReturnNotFoundAndNotModifyUser()
    {
        // Arrange
        Guid tenantId = _tenantContext.RequireTenantId();
        Guid originalRoleId = Guid.NewGuid();

        var user = User.Create(
            new Email("usuario@tenant1.com"),
            new PasswordHash("hashedPassword"),
            originalRoleId,
            tenantId,
            "Ana",
            "Lopez",
            TimeProvider.System);
        _userRepository.Users.Add(user);

        var command = new UpdateUserRoleCommand(user.Id, Guid.NewGuid());

        // Act
        var result = await _handler.HandleAsync(command, CancellationToken.None);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.NotFound, result.Error.Type);
        Assert.Equal("Role.NotFound", result.Error.Code);
        Assert.Equal(originalRoleId, user.RoleId);
        Assert.Equal(0, _unitOfWork.SaveChangesCount);
    }

    [Fact]
    public async Task HandleAsync_WhenRoleIsSuperAdminPlatformRole_ShouldReturnNotFoundAndNotModifyUser()
    {
        // Arrange
        Guid tenantId = _tenantContext.RequireTenantId();
        Guid originalRoleId = Guid.NewGuid();

        var user = User.Create(
            new Email("usuario@tenant1.com"),
            new PasswordHash("hashedPassword"),
            originalRoleId,
            tenantId,
            "Ana",
            "Lopez",
            TimeProvider.System);
        _userRepository.Users.Add(user);

        var platformRole = Role.CreatePlatformRole(
            Role.SuperAdminRoleId,
            PlatformScope.TenantId,
            PlatformRoles.SuperAdmin,
            TimeProvider.System);
        _roleRepository.Roles.Add(platformRole);

        var command = new UpdateUserRoleCommand(user.Id, Role.SuperAdminRoleId);

        // Act
        var result = await _handler.HandleAsync(command, CancellationToken.None);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.NotFound, result.Error.Type);
        Assert.Equal("Role.NotFound", result.Error.Code);
        Assert.Equal(originalRoleId, user.RoleId);
        Assert.Equal(0, _unitOfWork.SaveChangesCount);
    }

    [Fact]
    public async Task HandleAsync_WhenUserBelongsToAnotherTenant_ShouldReturnNotFoundAndNotModifyUser()
    {
        // Arrange
        Guid otherTenantId = Guid.NewGuid();
        Guid originalRoleId = Guid.NewGuid();
        Guid newRoleId = Guid.NewGuid();

        var foreignUser = User.Create(
            new Email("usuario@otrotenant.com"),
            new PasswordHash("hashedPassword"),
            originalRoleId,
            otherTenantId,
            "Luis",
            "Martinez",
            TimeProvider.System);
        _userRepository.Users.Add(foreignUser);

        var currentTenantRole = Role.Create(_tenantContext.RequireTenantId(), "RolActual", "Rol del tenant actual", TimeProvider.System);
        _roleRepository.Roles.Add(currentTenantRole);

        var command = new UpdateUserRoleCommand(foreignUser.Id, currentTenantRole.Id);

        // Act
        var result = await _handler.HandleAsync(command, CancellationToken.None);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.NotFound, result.Error.Type);
        Assert.Equal("User.NotFound", result.Error.Code);
        Assert.Equal(originalRoleId, foreignUser.RoleId);
        Assert.Equal(0, _unitOfWork.SaveChangesCount);
    }

    [Fact]
    public async Task HandleAsync_WhenTargetIsLastActiveTenantAdmin_ShouldReturnConflictAndNotChangeRole()
    {
        // Arrange
        Guid tenantId = _tenantContext.RequireTenantId();
        var tenantAdminRole = Role.CreateSystemRole(
            tenantId,
            TenantRoles.TenantAdmin,
            "Administrador del Tenant",
            [Permissions.Users.View, Permissions.Roles.View],
            TimeProvider.System);
        _roleRepository.Roles.Add(tenantAdminRole);

        var user = User.Create(
            new Email("unico.admin@nalunpos.com"),
            new PasswordHash("hashedPassword"),
            tenantAdminRole.Id,
            tenantId,
            "Unico",
            "Admin",
            TimeProvider.System);
        _userRepository.Users.Add(user);

        var lowerRole = Role.Create(
            tenantId,
            "RolOperador",
            null,
            [Permissions.Sales.View],
            TimeProvider.System);
        _roleRepository.Roles.Add(lowerRole);

        // Act
        var result = await _handler.HandleAsync(
            new UpdateUserRoleCommand(user.Id, lowerRole.Id),
            CancellationToken.None);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.Conflict, result.Error.Type);
        Assert.Equal("User.LastTenantAdmin", result.Error.Code);
        Assert.Equal(tenantAdminRole.Id, user.RoleId);
        Assert.Equal(0, _unitOfWork.SaveChangesCount);
        Assert.Equal(1, _guard.AcquireCount);
        Assert.Equal(0, _guard.CommitCount);
    }

    [Fact]
    public async Task HandleAsync_WhenAnotherActiveTenantAdminExists_ShouldAllowDemotion()
    {
        // Arrange
        Guid tenantId = _tenantContext.RequireTenantId();
        var tenantAdminRole = Role.CreateSystemRole(
            tenantId,
            TenantRoles.TenantAdmin,
            "Administrador del Tenant",
            [Permissions.Users.View, Permissions.Roles.View],
            TimeProvider.System);
        _roleRepository.Roles.Add(tenantAdminRole);

        var firstAdmin = User.Create(
            new Email("admin1@nalunpos.com"),
            new PasswordHash("hashedPassword"),
            tenantAdminRole.Id,
            tenantId,
            "Admin",
            "Uno",
            TimeProvider.System);
        var secondAdmin = User.Create(
            new Email("admin2@nalunpos.com"),
            new PasswordHash("hashedPassword"),
            tenantAdminRole.Id,
            tenantId,
            "Admin",
            "Dos",
            TimeProvider.System);
        _userRepository.Users.Add(firstAdmin);
        _userRepository.Users.Add(secondAdmin);

        var lowerRole = Role.Create(
            tenantId,
            "RolOperador",
            null,
            [Permissions.Sales.View],
            TimeProvider.System);
        _roleRepository.Roles.Add(lowerRole);

        // Act
        var result = await _handler.HandleAsync(
            new UpdateUserRoleCommand(firstAdmin.Id, lowerRole.Id),
            CancellationToken.None);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(lowerRole.Id, firstAdmin.RoleId);
        Assert.Equal(1, _unitOfWork.SaveChangesCount);
        Assert.Equal(1, _guard.AcquireCount);
        Assert.Equal(1, _guard.CommitCount);
    }

    [Fact]
    public async Task HandleAsync_WhenGrantPolicyRejects_ShouldReturnFailureAndNotChangeRole()
    {
        // Arrange
        Guid tenantId = _tenantContext.RequireTenantId();
        var user = User.Create(
            new Email("usuario.escalada@nalunpos.com"),
            new PasswordHash("hashedPassword"),
            Guid.NewGuid(),
            tenantId,
            "Usuario",
            "Escalada",
            TimeProvider.System);
        _userRepository.Users.Add(user);

        var highPrivilegeRole = Role.Create(
            tenantId,
            "RolAltoPrivilegio",
            null,
            [Permissions.Users.Update, Permissions.Roles.Create],
            TimeProvider.System);
        _roleRepository.Roles.Add(highPrivilegeRole);
        _grantPolicy.ErrorToReturn = DomainError.Forbidden(
            RoleErrorCodes.PermissionEscalation,
            "No puede conceder permisos que no posee.");

        // Act
        var result = await _handler.HandleAsync(
            new UpdateUserRoleCommand(user.Id, highPrivilegeRole.Id),
            CancellationToken.None);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.Forbidden, result.Error.Type);
        Assert.Equal(RoleErrorCodes.PermissionEscalation, result.Error.Code);
        Assert.NotEqual(highPrivilegeRole.Id, user.RoleId);
        Assert.Equal(0, _unitOfWork.SaveChangesCount);
    }

    [Fact]
    public void UpdateUserRoleCommand_ShouldNotAcceptTenantIdParameterOrProperty()
    {
        Assert.Null(typeof(UpdateUserRoleCommand).GetProperty("TenantId"));
        var constructor = typeof(UpdateUserRoleCommand).GetConstructors().Single();
        Assert.DoesNotContain(constructor.GetParameters(), p =>
            string.Equals(p.Name, "tenantId", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void UpdateUserRoleCommandHandler_MustNotDependOnSessionRevoker()
    {
        // El rol se evalúa desde BD en cada petición y el refresh lo recalcula:
        // cambiar el rol no revoca sesiones (ADR 0034). El handler no debe poder invocarlo.
        var constructor = typeof(UpdateUserRoleCommandHandler).GetConstructors().Single();
        Assert.DoesNotContain(constructor.GetParameters(), p =>
            p.ParameterType == typeof(IUserSessionRevoker));

        var fieldTypes = typeof(UpdateUserRoleCommandHandler)
            .GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            .Select(f => f.FieldType);
        Assert.DoesNotContain(typeof(IUserSessionRevoker), fieldTypes);
    }
}
