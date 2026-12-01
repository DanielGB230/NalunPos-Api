using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Pos.Infrastructure.Persistence.Context;

namespace Pos.Infrastructure.Authentication;

/// <summary>
/// Administra de forma segura y balanceada la conexión ADO.NET y las claves de
/// <c>SESSION_CONTEXT</c> en SQL Server durante la autenticación en <see cref="AuthUserLookup"/>.
/// </summary>
public sealed class SqlServerAuthenticationSessionScope : IAuthenticationSessionScope
{
    private const string AllowGlobalUserLookupKey = "AllowGlobalUserLookup";

    private const string SqlReadPreviousContext = """
        SELECT
            TRY_CAST(SESSION_CONTEXT(N'TenantId') AS UNIQUEIDENTIFIER) AS TenantId,
            TRY_CAST(SESSION_CONTEXT(N'IsSuperAdmin') AS INT) AS IsSuperAdmin
        """;

    private const string SqlSetGlobalLookupFlag =
        "EXEC sys.sp_set_session_context @key = N'" + AllowGlobalUserLookupKey + "', @value = @allowGlobalUserLookup;";

    private const string SqlSetFullAuthenticationScope = """
        EXEC sys.sp_set_session_context @key = N'AllowGlobalUserLookup', @value = @allowGlobalUserLookup;
        EXEC sys.sp_set_session_context @key = N'IsSuperAdmin', @value = @isSuperAdmin;
        EXEC sys.sp_set_session_context @key = N'TenantId', @value = @tenantId;
        """;

    private readonly PosDbContext _dbContext;
    private readonly ILogger _logger;

    public SqlServerAuthenticationSessionScope(
        PosDbContext dbContext,
        ILogger<SqlServerAuthenticationSessionScope>? logger = null)
    {
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
        _logger = logger ?? NullLogger<SqlServerAuthenticationSessionScope>.Instance;
    }

    public async Task<IAuthenticationSession> BeginAsync(CancellationToken cancellationToken = default)
    {
        var connection = _dbContext.Database.GetDbConnection();
        bool wasConnectionClosed = connection.State == ConnectionState.Closed;

        if (wasConnectionClosed)
        {
            await _dbContext.Database.OpenConnectionAsync(cancellationToken);
        }

        try
        {
            var (previousTenantId, previousIsSuperAdmin) = await ReadPreviousContextAsync(cancellationToken);
            return new SqlServerAuthenticationSession(
                this,
                _logger,
                wasConnectionClosed,
                previousTenantId,
                previousIsSuperAdmin);
        }
        catch
        {
            if (wasConnectionClosed)
            {
                await _dbContext.Database.CloseConnectionAsync();
            }

            throw;
        }
    }

    internal async Task SetGlobalUserLookupAsync(bool enabled, CancellationToken cancellationToken)
    {
        object[] parameters =
        [
            new SqlParameter("@allowGlobalUserLookup", SqlDbType.Int) { Value = enabled ? 1 : 0 }
        ];

        await _dbContext.Database.ExecuteSqlRawAsync(SqlSetGlobalLookupFlag, parameters, cancellationToken);
    }

    internal async Task SetTenantScopeAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        object[] parameters = CreateFullAuthenticationScopeParameters(tenantId, isSuperAdmin: 0);
        await _dbContext.Database.ExecuteSqlRawAsync(SqlSetFullAuthenticationScope, parameters, cancellationToken);
    }

    internal async Task RestoreAsync(
        Guid? previousTenantId,
        int? previousIsSuperAdmin,
        CancellationToken cancellationToken)
    {
        var connection = _dbContext.Database.GetDbConnection();
        if (connection.State != ConnectionState.Open)
        {
            return;
        }

        object[] parameters = CreateFullAuthenticationScopeParameters(previousTenantId, previousIsSuperAdmin);
        await _dbContext.Database.ExecuteSqlRawAsync(SqlSetFullAuthenticationScope, parameters, cancellationToken);
    }

    internal Task CloseConnectionAsync() => _dbContext.Database.CloseConnectionAsync();

    private async Task<(Guid? TenantId, int? IsSuperAdmin)> ReadPreviousContextAsync(
        CancellationToken cancellationToken)
    {
        var snapshot = await _dbContext.Database
            .SqlQueryRaw<AuthenticationSessionContextSnapshot>(SqlReadPreviousContext)
            .SingleOrDefaultAsync(cancellationToken);

        return snapshot is null
            ? (null, null)
            : (snapshot.TenantId, snapshot.IsSuperAdmin);
    }

    private static object[] CreateFullAuthenticationScopeParameters(Guid? tenantId, int? isSuperAdmin) =>
    [
        new SqlParameter("@allowGlobalUserLookup", SqlDbType.Int) { Value = 0 },
        new SqlParameter("@isSuperAdmin", SqlDbType.Int) { Value = isSuperAdmin ?? (object)DBNull.Value },
        new SqlParameter("@tenantId", SqlDbType.UniqueIdentifier) { Value = tenantId ?? (object)DBNull.Value }
    ];

    private sealed class AuthenticationSessionContextSnapshot
    {
        public Guid? TenantId { get; set; }

        public int? IsSuperAdmin { get; set; }
    }
}

