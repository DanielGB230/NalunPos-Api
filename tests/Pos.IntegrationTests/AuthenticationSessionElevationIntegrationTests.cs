using System.Data;
using System.Data.Common;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Pos.Domain.Authentication;
using Pos.Domain.Common;
using Pos.Domain.Entities;
using Pos.Domain.ValueObjects;
using Pos.Infrastructure.Authentication;
using Pos.Infrastructure.Persistence.Context;
using Pos.IntegrationTests.Fixtures;
using Xunit;

namespace Pos.IntegrationTests;

[Collection("IntegrationTests")]
public class AuthenticationSessionElevationIntegrationTests
{
    private readonly MsSqlTestFixture _fixture;

    public AuthenticationSessionElevationIntegrationTests(MsSqlTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task FindByHash_WhenPrimaryOperationAndCleanupBothFail_ShouldPropagatePrimaryExceptionAndLogCleanupFailure()
    {
        var interceptor = new FailingSessionContextInterceptor(failPrimary: true);
        var logger = new CapturingLogger<SqlServerAuthenticationSessionScope>();
        await using var db = _fixture.CreateDbContext(commandInterceptors: [interceptor]);
        var scope = new SqlServerAuthenticationSessionScope(db, logger);
        var store = new RefreshTokenStore(db, scope, TimeProvider.System);

        await Assert.ThrowsAsync<PrimaryFailureException>(() => store.FindByHashAsync("hash"));

        Assert.Contains(
            logger.Entries,
            entry => entry.Level == LogLevel.Error && entry.Exception is CleanupFailureException);
    }

    [Fact]
    public async Task FindByHash_WhenCleanupFailsWithoutPrimary_ShouldCloseConnectionAndNotLeakGlobalLookupFlag()
    {
        var interceptor = new FailingSessionContextInterceptor(failPrimary: false);
        var logger = new CapturingLogger<SqlServerAuthenticationSessionScope>();
        await using var db = _fixture.CreateDbContext(commandInterceptors: [interceptor]);
        var scope = new SqlServerAuthenticationSessionScope(db, logger);
        var store = new RefreshTokenStore(db, scope, TimeProvider.System);

        var result = await store.FindByHashAsync("hash");

        Assert.Null(result);
        Assert.Equal(ConnectionState.Closed, db.Database.GetDbConnection().State);
        Assert.Contains(
            logger.Entries,
            entry => entry.Level == LogLevel.Error && entry.Exception is CleanupFailureException);

        // La conexión física reutilizada desde el pool no debe conservar la elevación.
        await db.Database.OpenConnectionAsync();
        var (allowGlobal, _, _) = await ReadSessionContextAsync(db);
        Assert.Null(allowGlobal);
    }

    [Fact]
    public async Task FindByHash_WhenCleanupFailsOnAlreadyOpenConnection_ShouldCloseIt()
    {
        var interceptor = new FailingSessionContextInterceptor(failPrimary: false);
        await using var db = _fixture.CreateDbContext(commandInterceptors: [interceptor]);
        await db.Database.OpenConnectionAsync();
        Assert.Equal(ConnectionState.Open, db.Database.GetDbConnection().State);

        var scope = new SqlServerAuthenticationSessionScope(db);
        var store = new RefreshTokenStore(db, scope, TimeProvider.System);

        var result = await store.FindByHashAsync("hash");

        Assert.Null(result);
        Assert.Equal(ConnectionState.Closed, db.Database.GetDbConnection().State);
    }

    [Fact]
    public async Task FindByEmail_WhenCleanupFailsWithoutPrimary_ShouldFailClosedOnNextSessionOperation()
    {
        Guid tenantId = Guid.NewGuid();
        string email = $"elevation_{Guid.NewGuid():N}@tenant.test";

        await using (var seedDb = _fixture.CreateDbContext(tenantId))
        {
            var role = Role.CreateSystemRole(tenantId, TenantRoles.Cajero, "Cajero", permissions: null, TimeProvider.System);
            var user = User.Create(
                new Email(email),
                new PasswordHash("HASH"),
                role.Id,
                tenantId,
                "Elevation",
                "User",
                TimeProvider.System);

            seedDb.Roles.Add(role);
            seedDb.Users.Add(user);
            await seedDb.SaveChangesAsync();
        }

        var interceptor = new FailingSessionContextInterceptor(failPrimary: false);
        await using var db = _fixture.CreateDbContext(tenantId: null, isSuperAdmin: true, commandInterceptors: [interceptor]);
        var lookup = new AuthUserLookup(db, new SqlServerAuthenticationSessionScope(db));

        await Assert.ThrowsAsync<InvalidOperationException>(() => lookup.FindByEmailAsync(email));
        Assert.Equal(ConnectionState.Closed, db.Database.GetDbConnection().State);
    }

    [Fact]
    public async Task Elevation_DisposeAsync_WhenResetFails_ShouldBeIdempotentAndCloseConnection()
    {
        var interceptor = new FailingSessionContextInterceptor(failPrimary: false);
        var logger = new CapturingLogger<SqlServerAuthenticationSessionScope>();
        await using var db = _fixture.CreateDbContext(commandInterceptors: [interceptor]);
        var scope = new SqlServerAuthenticationSessionScope(db, logger);
        var session = await scope.BeginAsync();
        var elevation = await session.ElevateGlobalUserLookupAsync();

        await elevation.DisposeAsync();
        await elevation.DisposeAsync();
        await session.DisposeAsync();
        await session.DisposeAsync();

        Assert.Equal(ConnectionState.Closed, db.Database.GetDbConnection().State);
        Assert.Contains(
            logger.Entries,
            entry => entry.Level == LogLevel.Error && entry.Exception is CleanupFailureException);
    }

    [Fact]
    public async Task Rotate_WhenFirstAttemptFailsTransiently_ShouldReleaseSessionBeforeRetry()
    {
        var interceptor = new FailFirstUpdateInterceptor();
        await using var db = _fixture.CreateDbContext(commandInterceptors: [interceptor]);
        var innerScope = new SqlServerAuthenticationSessionScope(db);
        var scope = new CountingSessionScope(innerScope);
        var store = new RefreshTokenStore(db, scope, TimeProvider.System);

        Guid familyId = Guid.NewGuid();
        Guid userId = Guid.NewGuid();
        string currentHash = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
        string newHash = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");

        await using (var seedDb = _fixture.CreateDbContext())
        {
            var token = RefreshToken.CreateInitial(
                userId,
                currentHash,
                familyId,
                TimeSpan.FromDays(7),
                TimeSpan.FromDays(30),
                TimeProvider.System);

            seedDb.RefreshTokens.Add(token);
            await seedDb.SaveChangesAsync();
        }

        var outcome = await store.RotateAsync(
            currentHash,
            newHash,
            DateTime.UtcNow.AddMinutes(1),
            TimeSpan.FromDays(7));

        Assert.True(outcome.Success);
        Assert.Equal(["Begin", "Dispose", "Begin", "Dispose"], scope.Events);
    }

    [Fact]
    public async Task Restore_WhenFullScopeCommandFails_ShouldLogCleanupFailureAndCloseConnection()
    {
        var interceptor = new FailingFullScopeCommandInterceptor();
        var logger = new CapturingLogger<SqlServerAuthenticationSessionScope>();
        await using var db = _fixture.CreateDbContext(commandInterceptors: [interceptor]);
        var scope = new SqlServerAuthenticationSessionScope(db, logger);
        var store = new RefreshTokenStore(db, scope, TimeProvider.System);

        var result = await store.FindByHashAsync("hash");

        Assert.Null(result);
        Assert.Equal(ConnectionState.Closed, db.Database.GetDbConnection().State);
        Assert.Contains(
            logger.Entries,
            entry => entry.Level == LogLevel.Error && entry.Exception is CleanupFailureException);
    }

    [Fact]
    public async Task SetTenantScope_WhenFullScopeCommandFails_ShouldPropagateFailureAndCloseConnection()
    {
        var interceptor = new FailingFullScopeCommandInterceptor();
        await using var db = _fixture.CreateDbContext(commandInterceptors: [interceptor]);
        var scope = new SqlServerAuthenticationSessionScope(db);
        var session = await scope.BeginAsync();

        await using (session)
        {
            await Assert.ThrowsAsync<CleanupFailureException>(() => session.SetTenantScopeAsync(Guid.NewGuid()));
        }

        Assert.Equal(ConnectionState.Closed, db.Database.GetDbConnection().State);
    }

    [Fact]
    public async Task Begin_WhenReadPreviousContextFails_ShouldPropagateFailureAndCloseConnection()
    {
        var interceptor = new FailingPreviousContextReadInterceptor();
        await using var db = _fixture.CreateDbContext(commandInterceptors: [interceptor]);
        var scope = new SqlServerAuthenticationSessionScope(db);

        await Assert.ThrowsAsync<CleanupFailureException>(() => scope.BeginAsync());

        Assert.Equal(ConnectionState.Closed, db.Database.GetDbConnection().State);
    }

    private static async Task<(int? AllowGlobal, Guid? TenantId, int? IsSuperAdmin)> ReadSessionContextAsync(
        PosDbContext dbContext)
    {
        var connection = dbContext.Database.GetDbConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT
                TRY_CAST(SESSION_CONTEXT(N'AllowGlobalUserLookup') AS INT),
                TRY_CAST(SESSION_CONTEXT(N'TenantId') AS UNIQUEIDENTIFIER),
                TRY_CAST(SESSION_CONTEXT(N'IsSuperAdmin') AS INT);
            """;

        using var reader = await cmd.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());

        int? allowGlobal = await reader.IsDBNullAsync(0) ? null : reader.GetInt32(0);
        Guid? tenantId = await reader.IsDBNullAsync(1) ? null : reader.GetGuid(1);
        int? isSuperAdmin = await reader.IsDBNullAsync(2) ? null : reader.GetInt32(2);
        return (allowGlobal, tenantId, isSuperAdmin);
    }

    private sealed class FailingSessionContextInterceptor : DbCommandInterceptor
    {
        private readonly bool _failPrimary;

        public FailingSessionContextInterceptor(bool failPrimary)
        {
            _failPrimary = failPrimary;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (_failPrimary && command.CommandText.Contains("RefreshTokens", StringComparison.Ordinal))
            {
                throw new PrimaryFailureException();
            }

            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (IsElevationReset(command))
            {
                throw new CleanupFailureException();
            }

            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        private static bool IsElevationReset(DbCommand command)
        {
            if (!command.CommandText.Contains("AllowGlobalUserLookup", StringComparison.OrdinalIgnoreCase) ||
                command.CommandText.Contains("IsSuperAdmin", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            foreach (DbParameter parameter in command.Parameters)
            {
                if (string.Equals(parameter.ParameterName, "@allowGlobalUserLookup", StringComparison.OrdinalIgnoreCase) &&
                    parameter.Value is not null and not DBNull &&
                    Convert.ToInt32(parameter.Value, CultureInfo.InvariantCulture) == 0)
                {
                    return true;
                }
            }

            return false;
        }
    }

    private sealed class FailingFullScopeCommandInterceptor : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("AllowGlobalUserLookup", StringComparison.OrdinalIgnoreCase) &&
                command.CommandText.Contains("IsSuperAdmin", StringComparison.OrdinalIgnoreCase))
            {
                throw new CleanupFailureException();
            }

            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private sealed class FailingPreviousContextReadInterceptor : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("SESSION_CONTEXT", StringComparison.OrdinalIgnoreCase))
            {
                throw new CleanupFailureException();
            }

            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private sealed class FailFirstUpdateInterceptor : DbCommandInterceptor
    {
        private int _failed;

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("UPDATE", StringComparison.OrdinalIgnoreCase) &&
                Interlocked.Exchange(ref _failed, 1) == 0)
            {
                throw new TimeoutException("transient test failure");
            }

            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private sealed class CountingSessionScope : IAuthenticationSessionScope
    {
        private readonly IAuthenticationSessionScope _inner;

        public CountingSessionScope(IAuthenticationSessionScope inner)
        {
            _inner = inner;
        }

        public List<string> Events { get; } = [];

        public async Task<IAuthenticationSession> BeginAsync(CancellationToken cancellationToken = default)
        {
            Events.Add("Begin");
            var session = await _inner.BeginAsync(cancellationToken);
            return new CountingSession(session, Events);
        }

        private sealed class CountingSession : IAuthenticationSession
        {
            private readonly IAuthenticationSession _inner;
            private readonly List<string> _events;

            public CountingSession(IAuthenticationSession inner, List<string> events)
            {
                _inner = inner;
                _events = events;
            }

            public Task<IAsyncDisposable> ElevateGlobalUserLookupAsync(CancellationToken cancellationToken = default)
                => _inner.ElevateGlobalUserLookupAsync(cancellationToken);

            public Task SetTenantScopeAsync(Guid tenantId, CancellationToken cancellationToken = default)
                => _inner.SetTenantScopeAsync(tenantId, cancellationToken);

            public async ValueTask DisposeAsync()
            {
                _events.Add("Dispose");
                await _inner.DisposeAsync();
            }
        }
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, Exception? Exception, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
            => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Entries.Add((logLevel, exception, formatter(state, exception)));
        }
    }

    private sealed class PrimaryFailureException : Exception
    {
        public PrimaryFailureException()
            : base("primary failure")
        {
        }
    }

    private sealed class CleanupFailureException : Exception
    {
        public CleanupFailureException()
            : base("cleanup failure")
        {
        }
    }
}
