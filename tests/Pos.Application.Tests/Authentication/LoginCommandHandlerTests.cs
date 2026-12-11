using Pos.Application.Tests.Support;
using Pos.Application.Tests.Support.Fakes;
using Pos.Application.Authentication.Commands.Login;
using Pos.Application.Common.Authentication;
using Pos.Application.Common.Options;
using Pos.Domain.Common;
using Pos.Domain.Entities;
using Pos.Domain.Enums;
using Pos.Domain.ValueObjects;
using Xunit;

namespace Pos.Application.Tests.Authentication;

public class LoginCommandHandlerTests
{
    private readonly FakeAuthUserLookup _authUserLookup = new();
    private readonly FakePasswordHasher _passwordHasher = new();
    private readonly FakeDummyPasswordHash _dummyPasswordHash = new();
    private readonly FakeLoginLockoutStore _loginLockoutStore = new();
    private readonly FakeTokenGenerator _tokenGenerator = new();
    private readonly FakeTenantStatusReader _tenantStatusReader = new();
    private readonly FakeRefreshTokenStore _refreshTokenStore = new();
    private readonly FakeRefreshTokenGenerator _refreshTokenGenerator = new();
    private readonly TimeProvider _timeProvider = TimeProvider.System;
    private readonly RefreshTokenOptions _refreshTokenOptions = new() { RefreshTokenDays = 7 };
    private readonly LoginLockoutOptions _loginLockoutOptions = new();
    private readonly LoginCommandHandler _handler;

    public LoginCommandHandlerTests()
    {
        _handler = new LoginCommandHandler(
            _authUserLookup,
            _passwordHasher,
            _dummyPasswordHash,
            _loginLockoutStore,
            _tokenGenerator,
            _tenantStatusReader,
            _refreshTokenStore,
            _refreshTokenGenerator,
            _timeProvider,
            _refreshTokenOptions,
            _loginLockoutOptions);
    }

    [Fact]
    public async Task HandleAsync_WithValidSuperAdminCredentials_ShouldReturnSuccessResultWithTokenAndSuperAdminRole()
    {
        // Arrange
        var user = User.Create(
            new Email("superadmin@pos.com"),
            new PasswordHash(_passwordHasher.HashPassword("Password123!")),
            Role.SuperAdminRoleId,
            tenantId: null,
            firstName: "Super",
            lastName: "Admin",
            timeProvider: TimeProvider.System);
        _authUserLookup.Users.Add(user);

        var command = new LoginCommand("superadmin@pos.com", "Password123!", ClientAudience.Platform);

        // Act
        var result = await _handler.HandleAsync(command, CancellationToken.None);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Value);
        Assert.Equal("fake-jwt-token-for-user", result.Value.Token);
        Assert.Equal(user.Id, result.Value.UserId);
        Assert.Equal(Role.SuperAdminRoleId, result.Value.RoleId);
        Assert.Equal(PlatformRoles.SuperAdmin, result.Value.Role);
        Assert.Equal("superadmin@pos.com", result.Value.Email);
        Assert.Equal("Super Admin", result.Value.FullName);
        Assert.Null(result.Value.TenantId);
        Assert.Equal(FakeTokenGenerator.FixedExpiresAtUtc, result.Value.ExpiresAtUtc);
    }

    [Fact]
    public async Task HandleAsync_WithValidCredentials_ShouldReturnTheExpirationProvidedByTheTokenGenerator()
    {
        // Arrange: el generador es la única fuente de la expiración; el handler no calcula ninguna.
        var user = User.Create(
            new Email("expiration@pos.com"),
            new PasswordHash(_passwordHasher.HashPassword("Password123!")),
            Role.SuperAdminRoleId,
            tenantId: null,
            firstName: "Expiration",
            lastName: "Owner",
            timeProvider: TimeProvider.System);
        _authUserLookup.Users.Add(user);

        var command = new LoginCommand("expiration@pos.com", "Password123!", ClientAudience.Platform);

        // Act
        var result = await _handler.HandleAsync(command, CancellationToken.None);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Value);
        Assert.Equal("fake-jwt-token-for-user", result.Value.Token);
        Assert.Equal(FakeTokenGenerator.FixedExpiresAtUtc, result.Value.ExpiresAtUtc);
    }

    [Fact]
    public async Task HandleAsync_WithValidTenantUserCredentials_ShouldReturnSuccessWithTenantIdAndCanonicalRole()
    {
        // Arrange
        Guid tenantId = Guid.NewGuid();
        Guid tenantAdminRoleId = Guid.NewGuid();
        var user = User.Create(
            new Email("admin@tenant.com"),
            new PasswordHash(_passwordHasher.HashPassword("SecretPassword!")),
            tenantAdminRoleId,
            tenantId: tenantId,
            firstName: "Juan",
            lastName: "Pérez",
            timeProvider: TimeProvider.System);
        _authUserLookup.Users.Add(user);
        _authUserLookup.SetRoleName(tenantAdminRoleId, TenantRoles.TenantAdmin);
        _tenantStatusReader.SetStatus(tenantId, TenantStatus.Active);

        var command = new LoginCommand("admin@tenant.com", "SecretPassword!", ClientAudience.Tenant);

        // Act
        var result = await _handler.HandleAsync(command, CancellationToken.None);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(tenantId, result.Value.TenantId);
        Assert.Equal(tenantAdminRoleId, result.Value.RoleId);
        Assert.Equal(TenantRoles.TenantAdmin, result.Value.Role);
        Assert.Equal("admin@tenant.com", result.Value.Email);
        Assert.Equal("Juan Pérez", result.Value.FullName);
    }

    [Theory]
    [InlineData(TenantRoles.TenantAdmin)]
    [InlineData(TenantRoles.Supervisor)]
    [InlineData(TenantRoles.InventoryManager)]
    [InlineData(TenantRoles.Cajero)]
    public async Task HandleAsync_WithEachCanonicalTenantRole_ShouldReturnCorrespondingCanonicalRoleName(string canonicalRoleName)
    {
        // Arrange
        Guid tenantId = Guid.NewGuid();
        Guid roleId = Guid.NewGuid();
        var email = $"{canonicalRoleName.ToLowerInvariant()}@tenant.com";
        var user = User.Create(
            new Email(email),
            new PasswordHash(_passwordHasher.HashPassword("SecretPassword123!")),
            roleId,
            tenantId: tenantId,
            firstName: "Operador",
            lastName: canonicalRoleName,
            timeProvider: TimeProvider.System);

        _authUserLookup.Users.Add(user);
        _authUserLookup.SetRoleName(roleId, canonicalRoleName);
        _tenantStatusReader.SetStatus(tenantId, TenantStatus.Active);

        var command = new LoginCommand(email, "SecretPassword123!", ClientAudience.Tenant);

        // Act
        var result = await _handler.HandleAsync(command, CancellationToken.None);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(canonicalRoleName, result.Value.Role);
        Assert.Equal(roleId, result.Value.RoleId);
        Assert.Equal(tenantId, result.Value.TenantId);
    }

    [Fact]
    public async Task HandleAsync_WhenTenantIsPendingProvisioning_ShouldReturnForbiddenNotActiveAfterPassword()
    {
        // Arrange: credenciales válidas y contraseña correcta, pero tenant en PendingProvisioning
        Guid tenantId = Guid.NewGuid();
        var user = User.Create(
            new Email("pending@tenant.com"),
            new PasswordHash(_passwordHasher.HashPassword("Password123!")),
            Guid.NewGuid(),
            tenantId: tenantId,
            firstName: "Pending",
            lastName: "User",
            timeProvider: TimeProvider.System);
        _authUserLookup.Users.Add(user);
        _authUserLookup.SetRoleName(user.RoleId, TenantRoles.TenantAdmin);
        _tenantStatusReader.SetStatus(tenantId, TenantStatus.PendingProvisioning);

        var command = new LoginCommand("pending@tenant.com", "Password123!", ClientAudience.Tenant);

        // Act
        var result = await _handler.HandleAsync(command, CancellationToken.None);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.Forbidden, result.Error.Type);
        Assert.Equal(TenantAccessPolicy.NotActiveCode, result.Error.Code);
    }

    [Fact]
    public async Task HandleAsync_WhenTenantIsSuspended_ShouldReturnForbiddenSuspendedAfterPassword()
    {
        // Arrange: credenciales válidas, pero tenant suspendido
        Guid tenantId = Guid.NewGuid();
        var user = User.Create(
            new Email("suspended@tenant.com"),
            new PasswordHash(_passwordHasher.HashPassword("Password123!")),
            Guid.NewGuid(),
            tenantId: tenantId,
            firstName: "Suspended",
            lastName: "User",
            timeProvider: TimeProvider.System);
        _authUserLookup.Users.Add(user);
        _authUserLookup.SetRoleName(user.RoleId, TenantRoles.TenantAdmin);
        _tenantStatusReader.SetStatus(tenantId, TenantStatus.Suspended);

        var command = new LoginCommand("suspended@tenant.com", "Password123!", ClientAudience.Tenant);

        // Act
        var result = await _handler.HandleAsync(command, CancellationToken.None);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.Forbidden, result.Error.Type);
        Assert.Equal(TenantAccessPolicy.SuspendedCode, result.Error.Code);
    }

    [Fact]
    public async Task HandleAsync_WhenTenantDoesNotExist_ShouldReturnForbiddenNotActiveFailClosed()
    {
        // Arrange: credenciales válidas, pero el tenant no existe en el lector (null)
        Guid tenantId = Guid.NewGuid();
        var user = User.Create(
            new Email("missing@tenant.com"),
            new PasswordHash(_passwordHasher.HashPassword("Password123!")),
            Guid.NewGuid(),
            tenantId: tenantId,
            firstName: "Missing",
            lastName: "Tenant",
            timeProvider: TimeProvider.System);
        _authUserLookup.Users.Add(user);
        _authUserLookup.SetRoleName(user.RoleId, TenantRoles.TenantAdmin);
        // No se configura status → GetStatusAsync devuelve null (fail-closed)

        var command = new LoginCommand("missing@tenant.com", "Password123!", ClientAudience.Tenant);

        // Act
        var result = await _handler.HandleAsync(command, CancellationToken.None);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.Forbidden, result.Error.Type);
        Assert.Equal(TenantAccessPolicy.NotActiveCode, result.Error.Code);
    }

    [Fact]
    public async Task HandleAsync_WithInvalidCredentialsAgainstSuspendedTenant_ShouldReturn401GenericNotRevealingStatus()
    {
        // Arrange: tenant suspendido, pero contraseña incorrecta → debe devolver 401 genérico,
        // no revelar el estado del tenant sin credenciales válidas.
        Guid tenantId = Guid.NewGuid();
        var user = User.Create(
            new Email("suspended@tenant.com"),
            new PasswordHash(_passwordHasher.HashPassword("RightPassword!")),
            Guid.NewGuid(),
            tenantId: tenantId,
            firstName: "Suspended",
            lastName: "User",
            timeProvider: TimeProvider.System);
        _authUserLookup.Users.Add(user);
        _authUserLookup.SetRoleName(user.RoleId, TenantRoles.TenantAdmin);
        _tenantStatusReader.SetStatus(tenantId, TenantStatus.Suspended);

        var command = new LoginCommand("suspended@tenant.com", "WrongPassword!", ClientAudience.Tenant);

        // Act
        var result = await _handler.HandleAsync(command, CancellationToken.None);

        // Assert: mismo error genérico de credenciales inválidas
        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.Unauthorized, result.Error.Type);
        Assert.Equal("Credenciales de acceso inválidas.", result.Error.Message);
    }

    [Fact]
    public async Task HandleAsync_WithInactiveUser_ShouldReturnUnauthorizedError()
    {
        // Arrange
        var user = User.Create(
            new Email("inactive@tenant.com"),
            new PasswordHash(_passwordHasher.HashPassword("Password123!")),
            Guid.NewGuid(),
            tenantId: Guid.NewGuid(),
            firstName: "User",
            lastName: "Tenant",
            timeProvider: TimeProvider.System);
        user.Deactivate(TimeProvider.System);
        _authUserLookup.Users.Add(user);

        var command = new LoginCommand("inactive@tenant.com", "Password123!", ClientAudience.Tenant);

        // Act
        var result = await _handler.HandleAsync(command, CancellationToken.None);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.Unauthorized, result.Error.Type);
        Assert.Equal("Credenciales de acceso inválidas.", result.Error.Message);
    }

    [Fact]
    public async Task HandleAsync_WhenRoleIsCorruptedOrMissing_ShouldFailClosedWithUnauthorized()
    {
        // Arrange
        Guid tenantId = Guid.NewGuid();
        Guid missingRoleId = Guid.NewGuid();
        var user = User.Create(
            new Email("corrupt@tenant.com"),
            new PasswordHash(_passwordHasher.HashPassword("Password123!")),
            missingRoleId,
            tenantId: tenantId,
            firstName: "Test",
            lastName: "Corrupt",
            timeProvider: TimeProvider.System);

        _authUserLookup.Users.Add(user);
        _authUserLookup.SetRoleName(missingRoleId, "__CORRUPTED__");
        _tenantStatusReader.SetStatus(tenantId, TenantStatus.Active);

        var command = new LoginCommand("corrupt@tenant.com", "Password123!", ClientAudience.Tenant);

        // Act
        var result = await _handler.HandleAsync(command, CancellationToken.None);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.Unauthorized, result.Error.Type);
    }

    [Fact]
    public async Task HandleAsync_WhenTenantUserHasSuperAdminRoleId_ShouldFailClosedWithUnauthorized()
    {
        // Arrange: Estado inconsistente (TenantId no nulo con SuperAdminRoleId)
        var user = User.Create(
            new Email("escalated@tenant.com"),
            new PasswordHash(_passwordHasher.HashPassword("Password123!")),
            Role.SuperAdminRoleId,
            tenantId: Guid.NewGuid(),
            firstName: "Fake",
            lastName: "SuperAdmin",
            timeProvider: TimeProvider.System);
        _authUserLookup.Users.Add(user);

        var command = new LoginCommand("escalated@tenant.com", "Password123!", ClientAudience.Tenant);

        // Act
        var result = await _handler.HandleAsync(command, CancellationToken.None);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.Unauthorized, result.Error.Type);
    }

    [Fact]
    public async Task HandleAsync_WhenUserHasNullTenantIdWithoutSuperAdminRoleId_ShouldFailClosedWithUnauthorized()
    {
        // Arrange: Estado inconsistente (TenantId nulo sin SuperAdminRoleId)
        var user = User.Create(
            new Email("orphan@platform.com"),
            new PasswordHash(_passwordHasher.HashPassword("Password123!")),
            Guid.NewGuid(),
            tenantId: null,
            firstName: "Orphan",
            lastName: "User",
            timeProvider: TimeProvider.System);
        _authUserLookup.Users.Add(user);

        var command = new LoginCommand("orphan@platform.com", "Password123!", ClientAudience.Tenant);

        // Act
        var result = await _handler.HandleAsync(command, CancellationToken.None);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.Unauthorized, result.Error.Type);
    }

    [Fact]
    public async Task HandleAsync_WithNonExistentEmail_ShouldReturnUnauthorizedErrorWithoutRevealingEmailNotExists()
    {
        // Arrange
        var command = new LoginCommand("nonexistent@domain.com", "Password123!", ClientAudience.Tenant);

        // Act
        var result = await _handler.HandleAsync(command, CancellationToken.None);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.Unauthorized, result.Error.Type);
        Assert.Equal("Credenciales de acceso inválidas.", result.Error.Message);
    }

    [Fact]
    public async Task HandleAsync_WithNonExistentEmail_ShouldStillInvokePasswordVerificationOnce()
    {
        // Arrange: el usuario no existe, pero el handler debe pagar SIEMPRE un coste de
        // verificación equivalente para no filtrar la existencia por tiempo de respuesta.
        var command = new LoginCommand("nonexistent@domain.com", "Password123!", ClientAudience.Tenant);

        // Act
        var result = await _handler.HandleAsync(command, CancellationToken.None);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Same(_dummyPasswordHash.Value, Assert.Single(_passwordHasher.VerifyCalls));
    }

    [Fact]
    public async Task HandleAsync_WithInactiveUser_ShouldStillInvokePasswordVerificationOnce()
    {
        // Arrange
        var user = User.Create(
            new Email("inactive@tenant.com"),
            new PasswordHash(_passwordHasher.HashPassword("Password123!")),
            Guid.NewGuid(),
            tenantId: Guid.NewGuid(),
            firstName: "User",
            lastName: "Tenant",
            timeProvider: TimeProvider.System);
        user.Deactivate(TimeProvider.System);
        _authUserLookup.Users.Add(user);

        var command = new LoginCommand("inactive@tenant.com", "Password123!", ClientAudience.Tenant);

        // Act
        var result = await _handler.HandleAsync(command, CancellationToken.None);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Same(_dummyPasswordHash.Value, Assert.Single(_passwordHasher.VerifyCalls));
    }

    [Fact]
    public async Task HandleAsync_WithIncorrectPassword_ShouldVerifyStoredHashAndRegisterFailedAttempt()
    {
        // Arrange
        var user = CreateActiveTenantUser("wrong-password@tenant.com", "RightPassword!");
        var command = new LoginCommand("wrong-password@tenant.com", "WrongPassword!", ClientAudience.Tenant);

        // Act
        var result = await _handler.HandleAsync(command, CancellationToken.None);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.Unauthorized, result.Error.Type);
        Assert.Same(user.PasswordHash, Assert.Single(_passwordHasher.VerifyCalls));

        var failure = Assert.Single(_loginLockoutStore.FailedAttempts);
        Assert.Equal(user.Id, failure.UserId);
        Assert.Equal(user.TenantId, failure.TenantId);
        Assert.Equal(_loginLockoutOptions.MaxFailedAttempts, failure.Policy.MaxFailedAttempts);
        Assert.Empty(_loginLockoutStore.Resets);
    }

    [Fact]
    public async Task HandleAsync_WhenPasswordHasherThrowsInfrastructureException_PropagatesAndDoesNotRegisterFailedAttempt()
    {
        // Arrange: el hasher falla por infraestructura, no por contraseña incorrecta.
        var user = CreateActiveTenantUser("hasher-failure@tenant.com", "RightPassword!");
        _passwordHasher.VerifyException = new SimulatedInfrastructureException("fallo simulado de derivación");
        var command = new LoginCommand("hasher-failure@tenant.com", "AnyPassword!", ClientAudience.Tenant);

        // Act
        var exception = await Assert.ThrowsAsync<SimulatedInfrastructureException>(
            () => _handler.HandleAsync(command, CancellationToken.None));

        // Assert: se propaga y NUNCA se contabiliza como intento fallido.
        Assert.Equal("fallo simulado de derivación", exception.Message);
        Assert.Same(user.PasswordHash, Assert.Single(_passwordHasher.VerifyCalls));
        Assert.Empty(_loginLockoutStore.FailedAttempts);
        Assert.Empty(_loginLockoutStore.Resets);
    }

    [Fact]
    public async Task HandleAsync_WithValidCredentials_ShouldResetLoginLockoutState()
    {
        // Arrange
        var user = CreateActiveTenantUser("reset@tenant.com", "Password123!");
        var command = new LoginCommand("reset@tenant.com", "Password123!", ClientAudience.Tenant);

        // Act
        var result = await _handler.HandleAsync(command, CancellationToken.None);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal(user.Id, Assert.Single(_loginLockoutStore.Resets));
        Assert.Empty(_loginLockoutStore.FailedAttempts);
    }

    [Fact]
    public async Task HandleAsync_WhenAccountIsLockedOut_ShouldUseDummyVerificationAndNotTouchLockoutState()
    {
        // Arrange
        var user = CreateActiveTenantUser("locked@tenant.com", "Password123!");
        user.WithLockout(
            _loginLockoutOptions.MaxFailedAttempts,
            _timeProvider.GetUtcNow().UtcDateTime.AddMinutes(10));

        var command = new LoginCommand("locked@tenant.com", "Password123!", ClientAudience.Tenant);

        // Act
        var result = await _handler.HandleAsync(command, CancellationToken.None);

        // Assert: misma respuesta genérica, sin revelar el bloqueo ni la existencia.
        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.Unauthorized, result.Error.Type);
        Assert.Equal("Auth.InvalidCredentials", result.Error.Code);
        Assert.Same(_dummyPasswordHash.Value, Assert.Single(_passwordHasher.VerifyCalls));
        Assert.Empty(_loginLockoutStore.FailedAttempts);
        Assert.Empty(_loginLockoutStore.Resets);
    }

    private User CreateActiveTenantUser(string email, string password)
    {
        Guid tenantId = Guid.NewGuid();
        Guid roleId = Guid.NewGuid();
        var user = User.Create(
            new Email(email),
            new PasswordHash(_passwordHasher.HashPassword(password)),
            roleId,
            tenantId: tenantId,
            firstName: "Lockout",
            lastName: "User",
            timeProvider: TimeProvider.System);

        _authUserLookup.Users.Add(user);
        _authUserLookup.SetRoleName(roleId, TenantRoles.TenantAdmin);
        _tenantStatusReader.SetStatus(tenantId, TenantStatus.Active);
        return user;
    }

    [Fact]
    public async Task HandleAsync_WithIncorrectPassword_ShouldReturnIdenticalUnauthorizedError()
    {
        // Arrange
        var user = User.Create(
            new Email("user@tenant.com"),
            new PasswordHash(_passwordHasher.HashPassword("RightPassword!")),
            Guid.NewGuid(),
            tenantId: Guid.NewGuid(),
            firstName: "User",
            lastName: "Tenant",
            timeProvider: TimeProvider.System);
        _authUserLookup.Users.Add(user);

        var command = new LoginCommand("user@tenant.com", "WrongPassword!", ClientAudience.Tenant);

        // Act
        var result = await _handler.HandleAsync(command, CancellationToken.None);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal(ErrorType.Unauthorized, result.Error.Type);
        Assert.Equal("Credenciales de acceso inválidas.", result.Error.Message);
    }

    [Fact]
    public async Task HandleAsync_WhenStoredHashNeedsRehash_RehashesWithCurrentPolicyBeforeIssuingToken()
    {
        // Arrange: hash histórico con coste inferior. El handler debe recalcularlo con la
        // política vigente tras verificar la contraseña, antes de emitir el refresh token,
        // para que ambos cambios se persistan en el mismo SaveChanges.
        var user = CreateActiveTenantUser("rehash@tenant.com", "Password123!");
        var originalHash = user.PasswordHash;
        _passwordHasher.HashCalls.Clear();
        _passwordHasher.NeedsRehashResult = true;
        string? hashObservedAtIssue = null;
        _refreshTokenStore.OnIssue = _ => hashObservedAtIssue = user.PasswordHash.Value;

        var command = new LoginCommand("rehash@tenant.com", "Password123!", ClientAudience.Tenant);

        // Act
        var result = await _handler.HandleAsync(command, CancellationToken.None);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Same(originalHash, Assert.Single(_passwordHasher.NeedsRehashCalls));
        Assert.Same(originalHash, Assert.Single(_passwordHasher.VerifyCalls));
        Assert.Equal("Password123!", Assert.Single(_passwordHasher.HashCalls));
        Assert.NotSame(originalHash, user.PasswordHash);
        Assert.Equal("HASHED_Password123!", user.PasswordHash.Value);
        Assert.Equal("HASHED_Password123!", hashObservedAtIssue);
    }

    [Fact]
    public async Task HandleAsync_WhenStoredHashNeedsRehash_DoesNotRouteThroughUpdatePassword()
    {
        // Arrange: UpdatePassword marca UpdatedAtUtc porque representa un cambio real de
        // contraseña; RehashPassword no lo hace porque es una migración transparente. Si el
        // handler usara UpdatePassword, el timestamp dejaría de ser nulo. Esta es la prueba
        // de comportamiento de que el rehash no pasa por el flujo de cambio de contraseña.
        var user = CreateActiveTenantUser("rehash-not-update@tenant.com", "Password123!");
        Assert.Null(user.UpdatedAtUtc);
        _passwordHasher.NeedsRehashResult = true;

        var command = new LoginCommand("rehash-not-update@tenant.com", "Password123!", ClientAudience.Tenant);

        // Act
        var result = await _handler.HandleAsync(command, CancellationToken.None);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Equal("HASHED_Password123!", user.PasswordHash.Value);
        Assert.Null(user.UpdatedAtUtc);
    }

    [Fact]
    public async Task HandleAsync_WhenStoredHashIsCurrent_DoesNotRehash()
    {
        // Arrange
        var user = CreateActiveTenantUser("current@tenant.com", "Password123!");
        var originalHash = user.PasswordHash;
        _passwordHasher.HashCalls.Clear();
        _passwordHasher.NeedsRehashResult = false;

        var command = new LoginCommand("current@tenant.com", "Password123!", ClientAudience.Tenant);

        // Act
        var result = await _handler.HandleAsync(command, CancellationToken.None);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Same(originalHash, Assert.Single(_passwordHasher.NeedsRehashCalls));
        Assert.Empty(_passwordHasher.HashCalls);
        Assert.Same(originalHash, user.PasswordHash);
    }

    [Fact]
    public async Task HandleAsync_WithIncorrectPassword_DoesNotEvaluateOrApplyRehash()
    {
        // Arrange: la contraseña es incorrecta; el rehash solo puede decidirse tras un
        // login exitoso (nunca sobre un intento fallido).
        var user = CreateActiveTenantUser("no-rehash@tenant.com", "RightPassword!");
        var originalHash = user.PasswordHash;
        _passwordHasher.HashCalls.Clear();
        _passwordHasher.NeedsRehashResult = true;

        var command = new LoginCommand("no-rehash@tenant.com", "WrongPassword!", ClientAudience.Tenant);

        // Act
        var result = await _handler.HandleAsync(command, CancellationToken.None);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Empty(_passwordHasher.NeedsRehashCalls);
        Assert.Empty(_passwordHasher.HashCalls);
        Assert.Same(originalHash, user.PasswordHash);
    }

    [Fact]
    public async Task HandleAsync_WhenTenantIsNotActive_DoesNotRehash()
    {
        // Arrange: credenciales correctas pero tenant suspendido. No hay login efectivo,
        // así que no debe recalcularse ni mutarse el hash almacenado.
        var user = CreateActiveTenantUser("suspended-rehash@tenant.com", "Password123!");
        var originalHash = user.PasswordHash;
        _passwordHasher.HashCalls.Clear();
        _passwordHasher.NeedsRehashResult = true;
        _tenantStatusReader.SetStatus(user.TenantId!.Value, TenantStatus.Suspended);

        var command = new LoginCommand("suspended-rehash@tenant.com", "Password123!", ClientAudience.Tenant);

        // Act
        var result = await _handler.HandleAsync(command, CancellationToken.None);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Empty(_passwordHasher.NeedsRehashCalls);
        Assert.Empty(_passwordHasher.HashCalls);
        Assert.Same(originalHash, user.PasswordHash);
    }

    /// <summary>Falla de infraestructura simulada (no reservada por el runtime).</summary>
    private sealed class SimulatedInfrastructureException : Exception
    {
        public SimulatedInfrastructureException()
        {
        }

        public SimulatedInfrastructureException(string message)
            : base(message)
        {
        }

        public SimulatedInfrastructureException(string message, Exception innerException)
            : base(message, innerException)
        {
        }
    }
}
