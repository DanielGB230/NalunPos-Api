using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Pos.Application.Common.Interfaces;
using Pos.Domain.Common;
using Pos.Domain.Exceptions;
using Pos.Infrastructure.Persistence.Context;

namespace Pos.Infrastructure.Persistence;

/// <summary>
/// Implementación SQL Server de <see cref="ITenantAdminConcurrencyGuard"/> basada en
/// <c>sys.sp_getapplock</c> con propietario de transacción.
/// </summary>
/// <remarks>
/// El bloqueo es exclusivo, por tenant y visible para todas las réplicas de la API que
/// compartan la base de datos. Se adquiere en una conexión dedicada y se libera al confirmar,
/// al revertir o al romperse la conexión: <c>@LockOwner='Transaction'</c> garantiza que el
/// bloqueo nunca sobreviva a la transacción, aunque la liberación se cancele o falle con una
/// excepción distinta de <see cref="SqlException"/>. Con <c>@LockOwner='Session'</c> una
/// conexión devuelta al pool podía retener el recurso y bloquear a las operaciones siguientes.
/// </remarks>
/// <remarks>
/// La clase tiene una única responsabilidad: excluir mutuamente por tenant la comprobación del
/// último administrador y su escritura. No abre transacciones de EF Core ni depende de la
/// estrategia de reintentos del contexto: la transacción es propia de la conexión dedicada y
/// solo delimita la vida del bloqueo de aplicación.
/// </remarks>
public sealed class SqlServerTenantAdminConcurrencyGuard : ITenantAdminConcurrencyGuard
{
    private const int LockTimeoutMilliseconds = 15_000;

    private readonly PosDbContext _context;

    public SqlServerTenantAdminConcurrencyGuard(PosDbContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
    }

    public async Task<ITenantAdminConcurrencyGuardScope> AcquireAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        if (tenantId == PlatformScope.TenantId)
        {
            throw new ArgumentException("El identificador del tenant no puede estar vacío.", nameof(tenantId));
        }

        string connectionString = _context.Database.GetConnectionString()
            ?? throw new InvalidOperationException("La cadena de conexión de la base de datos no está configurada.");

        var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);

        SqlTransaction? transaction = null;

        try
        {
            transaction = (SqlTransaction)await connection.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken);

            int result = await AcquireApplicationLockAsync(connection, transaction, tenantId, cancellationToken);
            if (result < 0)
            {
                throw new ConcurrencyException(
                    $"No se pudo adquirir el bloqueo exclusivo del tenant '{tenantId}' para proteger al último TenantAdmin (código {result}).");
            }

            return new Scope(connection, transaction);
        }
        catch
        {
            if (transaction is not null)
            {
                await RollbackQuietlyAsync(transaction);
                await transaction.DisposeAsync();
            }

            await connection.DisposeAsync();
            throw;
        }
    }

    private static async Task<int> AcquireApplicationLockAsync(
        SqlConnection connection,
        SqlTransaction transaction,
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock
                @Resource = @resource,
                @LockMode = 'Exclusive',
                @LockOwner = 'Transaction',
                @LockTimeout = @lockTimeout;
            SELECT @result;
            """;
        command.Parameters.Add(new SqlParameter("@resource", SqlDbType.NVarChar, 255)
        {
            Value = BuildResource(tenantId)
        });
        command.Parameters.Add(new SqlParameter("@lockTimeout", SqlDbType.Int)
        {
            Value = LockTimeoutMilliseconds
        });

        object? value = await command.ExecuteScalarAsync(cancellationToken);
        return value is null or DBNull
            ? -999
            : Convert.ToInt32(value, CultureInfo.InvariantCulture);
    }

    private static async Task RollbackQuietlyAsync(SqlTransaction transaction)
    {
        try
        {
            await transaction.RollbackAsync(CancellationToken.None);
        }
        catch (Exception)
        {
            // Si la transacción ya terminó o la conexión se rompió, SQL Server libera el
            // bloqueo al cerrar la sesión; no hay nada más que revertir.
        }
    }

    private static string BuildResource(Guid tenantId) => $"NalunPos:TenantAdmin:{tenantId:D}";

    private sealed class Scope : ITenantAdminConcurrencyGuardScope
    {
        private SqlConnection? _connection;
        private SqlTransaction? _transaction;

        public Scope(SqlConnection connection, SqlTransaction transaction)
        {
            _connection = connection;
            _transaction = transaction;
        }

        public async Task CommitAsync(CancellationToken cancellationToken = default)
        {
            SqlTransaction? transaction = Interlocked.Exchange(ref _transaction, null);
            if (transaction is null)
            {
                return;
            }

            try
            {
                await transaction.CommitAsync(cancellationToken);
            }
            catch
            {
                await RollbackQuietlyAsync(transaction);
                throw;
            }
            finally
            {
                await transaction.DisposeAsync();
                await DisposeConnectionAsync();
            }
        }

        public async ValueTask DisposeAsync()
        {
            SqlTransaction? transaction = Interlocked.Exchange(ref _transaction, null);
            if (transaction is not null)
            {
                await RollbackQuietlyAsync(transaction);
                await transaction.DisposeAsync();
            }

            await DisposeConnectionAsync();
        }

        private async Task DisposeConnectionAsync()
        {
            SqlConnection? connection = Interlocked.Exchange(ref _connection, null);
            if (connection is not null)
            {
                await connection.DisposeAsync();
            }
        }
    }
}
