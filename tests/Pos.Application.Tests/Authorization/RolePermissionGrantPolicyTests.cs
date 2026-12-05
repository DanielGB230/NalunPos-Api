using Pos.Application.Common.Authorization;
using Pos.Application.Roles;
using Pos.Application.Tests.Support.Fakes;
using Pos.Domain.Common;
using Pos.Domain.Entities;
using Pos.Domain.Enums;
using Pos.Domain.ValueObjects;
using Xunit;

namespace Pos.Application.Tests.Authorization;

public class RolePermissionGrantPolicyTests
{
    private readonly FakeCurrentUserService _currentUserService = new();
    private readonly FakeUserRepository _userRepository = new();
    private readonly FakeCurrentUserPermissions _currentUserPermissions = new();
    private readonly RolePermissionGrantPolicy _policy;

    public RolePermissionGrantPolicyTests()
    {
        _policy = new RolePermissionGrantPolicy(
            _currentUserService,
            _userRepository,
            _currentUserPermissions);
    }

    [Fact]
    public async Task ValidateGrantAsync_WhenPermissionsAreSubsetOfActor_ReturnsNull()
    {
        SeedActor();
        _currentUserPermissions.Grant(Permissions.Inventory.View, Permissions.Inventory.AdjustStock);

        var error = await _policy.ValidateGrantAsync([Permissions.Inventory.View]);

        Assert.Null(error);
    }

    [Fact]
    public async Task ValidateGrantAsync_WhenPermissionNotOwnedByActor_ReturnsForbiddenEscalation()
    {
        SeedActor();
        _currentUserPermissions.Grant(Permissions.Inventory.View);

        var error = await _policy.ValidateGrantAsync(
            [Permissions.Inventory.View, Permissions.Users.Delete]);

        Assert.NotNull(error);
        Assert.Equal(ErrorType.Forbidden, error!.Type);
        Assert.Equal(RoleErrorCodes.PermissionEscalation, error.Code);
        Assert.Contains(Permissions.Users.Delete, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ValidateGrantAsync_WhenPermissionIsPlatform_ReturnsValidationNotAllowed()
    {
        SeedActor();
        _currentUserPermissions.Grant(Permissions.Platform.Tenants.Update);

        var error = await _policy.ValidateGrantAsync([Permissions.Platform.Tenants.Update]);

        Assert.NotNull(error);
        Assert.Equal(ErrorType.Validation, error!.Type);
        Assert.Equal(RoleErrorCodes.PermissionNotAllowed, error.Code);
    }

    [Fact]
    public async Task ValidateGrantAsync_WhenPermissionIsUnknown_ReturnsValidationNotAllowed()
    {
        SeedActor();
        _currentUserPermissions.Grant("Permissions.Unknown.Permission");

        var error = await _policy.ValidateGrantAsync(["Permissions.Unknown.Permission"]);

        Assert.NotNull(error);
        Assert.Equal(ErrorType.Validation, error!.Type);
        Assert.Equal(RoleErrorCodes.PermissionNotAllowed, error.Code);
    }

    [Fact]
    public async Task ValidateGrantAsync_WithEmptyPermissions_ReturnsNullWithoutAuthenticatedActor()
    {
        var error = await _policy.ValidateGrantAsync([]);

        Assert.Null(error);
    }

    [Fact]
    public async Task ValidateGrantAsync_WhenActorIsNotAuthenticated_ReturnsUnauthorized()
    {
        var error = await _policy.ValidateGrantAsync([Permissions.Inventory.View]);

        Assert.NotNull(error);
        Assert.Equal(ErrorType.Unauthorized, error!.Type);
    }

    [Fact]
    public async Task ValidateGrantAsync_WhenActorIsInactive_ReturnsUnauthorized()
    {
        var actor = SeedActor();
        actor.Deactivate(TimeProvider.System);

        var error = await _policy.ValidateGrantAsync([Permissions.Inventory.View]);

        Assert.NotNull(error);
        Assert.Equal(ErrorType.Unauthorized, error!.Type);
    }

    [Fact]
    public async Task ValidateGrantAsync_NormalizesDuplicatesAndWhitespaceBeforeEvaluating()
    {
        SeedActor();
        _currentUserPermissions.Grant(Permissions.Inventory.View);

        var error = await _policy.ValidateGrantAsync(
            [$"  {Permissions.Inventory.View}  ", Permissions.Inventory.View]);

        Assert.Null(error);
    }

    private User SeedActor()
    {
        var actor = User.Create(
            new Email("actor.policy@nalunpos.com"),
            new PasswordHash("hashedPassword"),
            Guid.NewGuid(),
            Guid.NewGuid(),
            "Actor",
            "Policy",
            TimeProvider.System);

        _userRepository.Users.Add(actor);
        _currentUserService.UserId = actor.Id;
        return actor;
    }
}
