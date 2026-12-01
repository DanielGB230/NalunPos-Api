using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pos.Application.Common.Authentication;
using Pos.Application.Common.Interfaces;
using Pos.Domain.Common;
using Pos.Domain.Entities;
using Pos.Domain.Enums;
using Pos.Infrastructure.Persistence.Context;

namespace Pos.Infrastructure.Authentication;

/// <summary>
/// Persistencia atómica del bloqueo progresivo por cuenta bajo RLS.
///
/// El incremento del contador y el cálculo del fin de bloqueo se ejecutan en una única
/// sentencia <c>UPDATE</c>. SQL Server toma el lock de actualización de la fila y evalúa
/// los valores originales para todas las asignaciones, de modo que dos intentos
/// concurrentes no pueden perder incrementos ni sobrescribirse.
///
/// Se usa la elevación acotada de <c>AllowGlobalUserLookup</c> (F1.G.12) porque el login
/// ocurre sin tenant resuelto en la petición. No se reintroducen Enable/Disable.
/// </summary>
public sealed class LoginLockoutStore : ILoginLockoutStore
{
    private const string AuditTableName = "Users";

    private readonly PosDbContext _dbContext;
    private readonly IAuthenticationSessionScope _sessionScope;
    private readonly TimeProvider _timeProvider;

    public LoginLockoutStore(
        PosDbContext dbContext,
        IAuthenticationSessionScope sessionScope,
        TimeProvider timeProvider)
    {
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
        _sessionScope = sessionScope ?? throw new ArgumentNullException(nameof(sessionScope));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task RegisterFailedAttemptAsync(
        Guid userId,
        Guid? tenantId,
        LoginLockoutPolicy policy,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if (userId == Guid.Empty)
        {
            throw new ArgumentException("El identificador de usuario es requerido.", nameof(userId));
        }

        DateTime nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        int baseSeconds = ToWholeSeconds(policy.BaseLockoutDuration);
        int maxSeconds = ToWholeSeconds(policy.MaxLockoutDuration);

        await using var session = await _sessionScope.BeginAsync(cancellationToken);

        LoginLockoutState? state;
        await using (await session.ElevateGlobalUserLookupAsync(cancellationToken))
        {
            await _dbContext.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE [dbo].[Users]
                SET
                    [FailedLoginAttempts] = [FailedLoginAttempts] + 1,
                    [LockoutEndUtc] = CASE
                        WHEN [FailedLoginAttempts] + 1 >= {policy.MaxFailedAttempts}
                        THEN DATEADD(
                            SECOND,
                            CASE
                                WHEN {policy.GrowthFactor} <= 1 THEN {baseSeconds}
                                ELSE CASE
                                    WHEN {baseSeconds} * POWER(
                                        {policy.GrowthFactor},
                                        [FailedLoginAttempts] + 1 - {policy.MaxFailedAttempts}) > {maxSeconds}
                                    THEN {maxSeconds}
                                    ELSE CAST({baseSeconds} * POWER(
                                        {policy.GrowthFactor},
                                        [FailedLoginAttempts] + 1 - {policy.MaxFailedAttempts}) AS INT)
                                END
                            END,
                            {nowUtc})
                        ELSE NULL
                    END,
                    [UpdatedAtUtc] = {nowUtc}
                WHERE [Id] = {userId};
                """, cancellationToken);

            state = await _dbContext.Database
                .SqlQuery<LoginLockoutState>($"""
                    SELECT [FailedLoginAttempts], [LockoutEndUtc]
                    FROM [dbo].[Users]
                    WHERE [Id] = {userId}
                    """)
                .SingleOrDefaultAsync(cancellationToken);
        }

        if (state?.LockoutEndUtc is not { } rawLockoutEndUtc)
        {
            return;
        }

        DateTime lockoutEndUtc = DateTime.SpecifyKind(rawLockoutEndUtc, DateTimeKind.Utc);
        if (lockoutEndUtc <= nowUtc)
        {
            return;
        }

        // La auditoría necesita el scope del tenant para superar el predicado de bloqueo
        // de AuditLogs; SuperAdmin se audita en el ámbito de plataforma (Guid.Empty).
        if (tenantId.HasValue)
        {
            await session.SetTenantScopeAsync(tenantId.Value, cancellationToken);
        }

        _dbContext.AuditLogs.Add(AuditLog.Create(
            tenantId ?? PlatformScope.TenantId,
            AuditTableName,
            userId.ToString(),
            AuditAction.Update,
            userId,
            oldValues: null,
            newValues: JsonSerializer.Serialize(new
            {
                state.FailedLoginAttempts,
                LockoutEndUtc = lockoutEndUtc
            }),
            _timeProvider));

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task ResetAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        if (userId == Guid.Empty)
        {
            throw new ArgumentException("El identificador de usuario es requerido.", nameof(userId));
        }

        DateTime nowUtc = _timeProvider.GetUtcNow().UtcDateTime;

        await using var session = await _sessionScope.BeginAsync(cancellationToken);
        await using (await session.ElevateGlobalUserLookupAsync(cancellationToken))
        {
            await _dbContext.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE [dbo].[Users]
                SET
                    [FailedLoginAttempts] = 0,
                    [LockoutEndUtc] = NULL,
                    [UpdatedAtUtc] = {nowUtc}
                WHERE [Id] = {userId};
                """, cancellationToken);
        }
    }

    private static int ToWholeSeconds(TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero)
        {
            return 1;
        }

        return checked((int)Math.Ceiling(duration.TotalSeconds));
    }

    /// <summary>
    /// Proyección de solo lectura usada por <c>SqlQuery</c>; no forma parte del modelo EF.
    /// </summary>
    private sealed class LoginLockoutState
    {
        public int FailedLoginAttempts { get; set; }

        public DateTime? LockoutEndUtc { get; set; }
    }
}
