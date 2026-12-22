using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Pos.Application.Users.Commands;
using Pos.Domain.Common;
using Pos.Domain.Entities;
using Pos.Domain.Interfaces;
using Pos.Domain.ValueObjects;
using Pos.Infrastructure.Persistence.Repositories;
using Pos.IntegrationTests.Fixtures;
using Xunit;

namespace Pos.IntegrationTests;

/// <summary>
/// F1.J.0.b.4: invariante del último TenantAdmin bajo concurrencia real en SQL Server.
/// </summary>
/// <remarks>
/// Dos operaciones administrativas simultáneas sobre los dos únicos TenantAdmin activos de un
/// tenant no pueden dejar al tenant sin administrador. La prueba ensancha de forma determinista
/// la ventana entre la lectura del conteo y la escritura (decorador de <see cref="IUserRepository"/>
/// que retrasa después de <c>CountActiveByRoleAsync</c>) para que la carrera sea reproducible:
/// con la comprobación no atómica ambas operaciones leen 2 administradores y ambas confirman;
/// con la serialización atómica solo una confirma y la otra recibe <c>User.LastTenantAdmin</c>.
/// </remarks>
[Collection("IntegrationTests")]
public class TenantAdminLastAdminConcurrencySqlServerIntegrationTests
{
    private static readonly TimeSpan RaceWindow = TimeSpan.FromMilliseconds(300);

    private readonly MsSqlTestFixture _fixture;

    public TenantAdminLastAdminConcurrencySqlServerIntegrationTests(MsSqlTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task ConcurrentDeactivations_OfTheTwoOnlyTenantAdmins_KeepAtLeastOneAdministrator()
    {
        Setup setup = await SeedTenantWithTwoAdminsAsync();

        var replica1 = CreateProvider(setup.TenantId);
        var replica2 = CreateProvider(setup.TenantId);

        using var scope1 = replica1.CreateScope();
        using var scope2 = replica2.CreateScope();

        var handler1 = ActivatorUtilities.CreateInstance<DeactivateUserCommandHandler>(scope1.ServiceProvider);
        var handler2 = ActivatorUtilities.CreateInstance<DeactivateUserCommandHandler>(scope2.ServiceProvider);

        var results = await RunConcurrentlyAsync(
            () => handler1.HandleAsync(new DeactivateUserCommand(setup.Admin1Id), CancellationToken.None),
            () => handler2.HandleAsync(new DeactivateUserCommand(setup.Admin2Id), CancellationToken.None));

        await AssertSingleAdministratorRemains(results, setup);
    }

    [Fact]
    public async Task ConcurrentRoleChanges_OfTheTwoOnlyTenantAdmins_KeepAtLeastOneAdministrator()
    {
        Setup setup = await SeedTenantWithTwoAdminsAsync();

        var replica1 = CreateProvider(setup.TenantId);
        var replica2 = CreateProvider(setup.TenantId);

        using var scope1 = replica1.CreateScope();
        using var scope2 = replica2.CreateScope();

        var handler1 = ActivatorUtilities.CreateInstance<UpdateUserRoleCommandHandler>(scope1.ServiceProvider);
        var handler2 = ActivatorUtilities.CreateInstance<UpdateUserRoleCommandHandler>(scope2.ServiceProvider);

        var results = await RunConcurrentlyAsync(
            () => handler1.HandleAsync(new UpdateUserRoleCommand(setup.Admin1Id, setup.LowerRoleId), CancellationToken.None),
            () => handler2.HandleAsync(new UpdateUserRoleCommand(setup.Admin2Id, setup.LowerRoleId), CancellationToken.None));

        await AssertSingleAdministratorRemains(results, setup);
    }

    private static async Task<Result<T>[]> RunConcurrentlyAsync<T>(
        Func<Task<Result<T>>> first,
        Func<Task<Result<T>>> second)
    {
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Task<Result<T>> task1 = Task.Run(async () =>
        {
            await start.Task.ConfigureAwait(false);
            return await first().ConfigureAwait(false);
        });

        Task<Result<T>> task2 = Task.Run(async () =>
        {
            await start.Task.ConfigureAwait(false);
            return await second().ConfigureAwait(false);
        });

        start.SetResult();
        return await Task.WhenAll(task1, task2);
    }

    private async Task AssertSingleAdministratorRemains<T>(Result<T>[] results, Setup setup)
    {
        // Exactamente una operación puede confirmar: si ambas confirman, el tenant queda sin admin.
        Assert.Single(results, result => result.IsSuccess);

        Result<T> failure = Assert.Single(results, result => result.IsFailure);
        Assert.Equal(ErrorType.Conflict, failure.Error.Type);
        Assert.Equal("User.LastTenantAdmin", failure.Error.Code);

        await using var verify = _fixture.CreateDbContext(tenantId: null, isSuperAdmin: true);
        int activeAdmins = await verify.Users
            .IgnoreQueryFilters()
            .CountAsync(user =>
                user.TenantId == setup.TenantId &&
                user.RoleId == setup.TenantAdminRoleId &&
                user.IsActive);

        Assert.Equal(1, activeAdmins);
    }

    private async Task<Setup> SeedTenantWithTwoAdminsAsync()
    {
        Guid tenantId = Guid.NewGuid();
        string unique = tenantId.ToString("N")[..8];

        await using (var db = _fixture.CreateDbContext(tenantId: null, isSuperAdmin: true))
        {
            var tenant = Tenant.Create($"Empresa LastAdmin {unique}", $"TAX-LA-{unique}", "USD", TimeProvider.System);
            Result activation = tenant.Activate(TimeProvider.System);
            Assert.True(activation.IsSuccess);

            db.Tenants.Add(tenant);
            await db.SaveChangesAsync();
        }

        // El primer proveedor aprovisiona los roles por defecto y el TenantAdmin inicial.
        IServiceProvider replica1 = CreateProvider(tenantId);

        Guid tenantAdminRoleId;
        Guid admin1Id;

        using (var scope = replica1.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Pos.Infrastructure.Persistence.Context.PosDbContext>();
            var adminRole = await db.Roles.SingleAsync(role =>
                role.TenantId == tenantId && role.Name == TenantRoles.TenantAdmin);
            var defaultAdmin = await db.Users.SingleAsync(user =>
                user.TenantId == tenantId && user.RoleId == adminRole.Id);

            tenantAdminRoleId = adminRole.Id;
            admin1Id = defaultAdmin.Id;
        }

        Guid admin2Id;
        Guid lowerRoleId;

        await using (var db = _fixture.CreateDbContext(tenantId: null, isSuperAdmin: true))
        {
            var lowerRole = Role.Create(
                tenantId,
                $"Operador {unique}",
                "Rol sin privilegios administrativos",
                [],
                TimeProvider.System);

            var admin2 = User.Create(
                new Email($"admin2_{unique}@lastadmin.test"),
                new PasswordHash("hashedpass"),
                tenantAdminRoleId,
                tenantId,
                "Admin",
                "Dos",
                TimeProvider.System);

            db.Roles.Add(lowerRole);
            db.Users.Add(admin2);
            await db.SaveChangesAsync();

            lowerRoleId = lowerRole.Id;
            admin2Id = admin2.Id;
        }

        return new Setup(tenantId, tenantAdminRoleId, lowerRoleId, admin1Id, admin2Id);
    }

    private IServiceProvider CreateProvider(Guid tenantId)
    {
        return _fixture.CreateServiceProvider(
            tenantId: tenantId,
            configureServices: services =>
            {
                services.RemoveAll<IUserRepository>();
                services.AddScoped<UserRepository>();
                services.AddScoped<IUserRepository>(provider => new DelayAfterCountUserRepository(
                    provider.GetRequiredService<UserRepository>(),
                    RaceWindow));
            });
    }

    private sealed record Setup(
        Guid TenantId,
        Guid TenantAdminRoleId,
        Guid LowerRoleId,
        Guid Admin1Id,
        Guid Admin2Id);

    /// <summary>
    /// Decorador de pruebas que retrasa la escritura después de leer el conteo de administradores,
    /// haciendo determinista la ventana de carrera que la comprobación no atómica no cubre.
    /// </summary>
    private sealed class DelayAfterCountUserRepository : IUserRepository
    {
        private readonly IUserRepository _inner;
        private readonly TimeSpan _delay;

        public DelayAfterCountUserRepository(IUserRepository inner, TimeSpan delay)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _delay = delay;
        }

        public Task<User?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
            => _inner.GetByIdAsync(id, cancellationToken);

        public Task<User?> GetByEmailAsync(string email, CancellationToken cancellationToken = default)
            => _inner.GetByEmailAsync(email, cancellationToken);

        public Task AddAsync(User user, CancellationToken cancellationToken = default)
            => _inner.AddAsync(user, cancellationToken);

        public void Update(User user) => _inner.Update(user);

        public async Task<int> CountActiveByRoleAsync(
            Guid tenantId,
            Guid roleId,
            CancellationToken cancellationToken = default)
        {
            int count = await _inner.CountActiveByRoleAsync(tenantId, roleId, cancellationToken);
            await Task.Delay(_delay, cancellationToken);
            return count;
        }

        public Task<(IReadOnlyList<User> Items, int TotalCount)> GetPagedAsync(
            int pageNumber,
            int pageSize,
            string? searchTerm,
            bool? isActive = null,
            CancellationToken cancellationToken = default)
            => _inner.GetPagedAsync(pageNumber, pageSize, searchTerm, isActive, cancellationToken);
    }
}
