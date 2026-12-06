using System.Data;
using System.Diagnostics;
using Microsoft.Data.SqlClient;
using Pos.Application.Common.Interfaces;
using Pos.Infrastructure.Persistence;
using Pos.Infrastructure.Persistence.Context;
using Pos.IntegrationTests.Fixtures;
using Xunit;

namespace Pos.IntegrationTests;

/// <summary>
/// F1.J.0.b.2.1: el bloqueo exclusivo por tenant no puede sobrevivir a una liberación fallida.
/// </summary>
/// <remarks>
/// Con <c>@LockOwner='Session'</c> sobre una conexión del pool, una cancelación o una excepción
/// distinta de <see cref="SqlException"/> durante la liberación devuelve la conexión al pool con
/// el bloqueo de sesión todavía adquirido: el SPID sigue vivo y el recurso queda retenido hasta
/// que se cierre la conexión física. La corrección usa <c>@LockOwner='Transaction'</c> sobre una
/// transacción propia de la conexión dedicada del guard, de modo que el bloqueo se libera al
/// confirmar, al revertir o al romperse la conexión.
/// </remarks>
[Collection("IntegrationTests")]
public class TenantAdminConcurrencyGuardLockReleaseSqlServerIntegrationTests
{
    private readonly MsSqlTestFixture _fixture;

    public TenantAdminConcurrencyGuardLockReleaseSqlServerIntegrationTests(MsSqlTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task CancelledRelease_DoesNotRetainTenantLock()
    {
        Guid tenantId = Guid.NewGuid();

        await using PosDbContext db = _fixture.CreateDbContext(tenantId: null, isSuperAdmin: true);
        var guard = new SqlServerTenantAdminConcurrencyGuard(db);

        ITenantAdminConcurrencyGuardScope scope = await guard.AcquireAsync(tenantId);

        // La conexión de comprobación se abre mientras la del guard sigue en uso, de modo que
        // el pool no puede entregar la misma sesión física: los app locks son reentrantes y una
        // comprobación sobre el mismo SPID daría un falso positivo.
        await using var probe = new SqlConnection(_fixture.ConnectionString);
        await probe.OpenAsync();
        await using var probeTransaction = (SqlTransaction)await probe.BeginTransactionAsync();

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => scope.CommitAsync(cancellation.Token));
        await scope.DisposeAsync();

        int result = await TryAcquireAsync(probe, probeTransaction, tenantId, lockTimeoutMilliseconds: 2_000);
        await probeTransaction.RollbackAsync();

        Assert.True(
            result >= 0,
            $"Una liberación cancelada retuvo el bloqueo del tenant '{tenantId}' (código {result}).");
    }

    [Fact]
    public async Task AfterCancelledRelease_NextAcquireSucceedsImmediately()
    {
        Guid tenantId = Guid.NewGuid();

        await using PosDbContext db = _fixture.CreateDbContext(tenantId: null, isSuperAdmin: true);
        var guard = new SqlServerTenantAdminConcurrencyGuard(db);

        ITenantAdminConcurrencyGuardScope scope = await guard.AcquireAsync(tenantId);

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => scope.CommitAsync(cancellation.Token));
        await scope.DisposeAsync();

        var stopwatch = Stopwatch.StartNew();
        ITenantAdminConcurrencyGuardScope next = await guard.AcquireAsync(tenantId);
        stopwatch.Stop();
        await next.CommitAsync();

        Assert.True(
            stopwatch.Elapsed < TimeSpan.FromSeconds(5),
            $"El siguiente AcquireAsync del tenant '{tenantId}' tardó {stopwatch.Elapsed}; el bloqueo no se liberó.");
    }

    private static async Task<int> TryAcquireAsync(
        SqlConnection connection,
        SqlTransaction transaction,
        Guid tenantId,
        int lockTimeoutMilliseconds)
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
            Value = $"NalunPos:TenantAdmin:{tenantId:D}"
        });
        command.Parameters.Add(new SqlParameter("@lockTimeout", SqlDbType.Int)
        {
            Value = lockTimeoutMilliseconds
        });

        object? value = await command.ExecuteScalarAsync();
        return value is null or DBNull ? -999 : Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture);
    }
}
