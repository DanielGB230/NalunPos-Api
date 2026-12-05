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
/// <c>sys.sp_getapplock</c> con propietario de sesión.
/// </summary>
/// <remarks>
/// El bloqueo es exclusivo, por tenant y visible para todas las réplicas de la API que
/// compartan la base de datos. Se adquiere en una conexión dedicada y se libera de forma
/// explícita al confirmar o al liberar el ámbito, de modo que la lectura del conteo y la
/// escritura del cambio de rol o de la desactivación forman una única sección crítica.
/// No abre una transacción de EF Core: la estrategia de reintentos configurada no admite
/// transacciones iniciadas por el usuario, y el bloqueo de aplicación ya garantiza la
/// exclusión mutua entre las operaciones cooperantes.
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

        try
        {
            int result = await AcquireApplicationLockAsync(connection, tenantId, cancellationToken);
            if (result < 0)
            {
                throw new ConcurrencyException(
                    $"No se pudo adquirir el bloqueo exclusivo del tenant '{tenantId}' para proteger al último TenantAdmin (código {result}).");
            }

            return new Scope(connection, tenantId);
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private static async Task<int> AcquireApplicationLockAsync(
        SqlConnection connection,
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock
                @Resource = @resource,
                @LockMode = 'Exclusive',
                @LockOwner = 'Session',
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

    private static async Task ReleaseApplicationLockAsync(
        SqlConnection connection,
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            DECLARE @result int;
            EXEC @result = sys.sp_releaseapplock
                @Resource = @resource,
                @LockOwner = 'Session';
            SELECT @result;
            """;
        command.Parameters.Add(new SqlParameter("@resource", SqlDbType.NVarChar, 255)
        {
            Value = BuildResource(tenantId)
        });

        await command.ExecuteScalarAsync(cancellationToken);
    }

    private static string BuildResource(Guid tenantId) => $"NalunPos:TenantAdmin:{tenantId:D}";

    private sealed class Scope : ITenantAdminConcurrencyGuardScope
    {
        private SqlConnection? _connection;
        private readonly Guid _tenantId;

        public Scope(SqlConnection connection, Guid tenantId)
        {
            _connection = connection;
            _tenantId = tenantId;
        }

        public Task CommitAsync(CancellationToken cancellationToken = default)
            => ReleaseAsync(cancellationToken);

        public ValueTask DisposeAsync() => new(ReleaseAsync(CancellationToken.None));

        private async Task ReleaseAsync(CancellationToken cancellationToken)
        {
            SqlConnection? connection = Interlocked.Exchange(ref _connection, null);
            if (connection is null)
            {
                return;
            }

            try
            {
                await ReleaseApplicationLockAsync(connection, _tenantId, cancellationToken);
            }
            catch (SqlException)
            {
                // Si la conexión ya no está disponible, el servidor libera el bloqueo al cerrarla.
            }
            finally
            {
                await connection.DisposeAsync();
            }
        }
    }
}
