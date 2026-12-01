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
        int counterCap = ComputeCounterCap(policy, baseSeconds, maxSeconds);

        await using var session = await _sessionScope.BeginAsync(cancellationToken);

        LoginLockoutState? state;
        await using (await session.ElevateGlobalUserLookupAsync(cancellationToken))
        {
            // El contador se acota en el punto de saturación de la política
            // (MaxFailedAttempts + exponente en el que base * growth^exponente >= tope).
            // Con el contador acotado, el exponente de POWER nunca supera el de saturación
            // y el factor está validado entre 1.0 y 10.0: POWER no puede desbordar float.
            // Al llegar al tope se devuelve MaxLockoutSeconds sin evaluar POWER.
            await _dbContext.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE u
                SET
                    u.[FailedLoginAttempts] = v.[NewCount],
                    u.[LockoutEndUtc] = CASE
                        WHEN v.[NewCount] < {policy.MaxFailedAttempts} THEN NULL
                        ELSE DATEADD(
                            SECOND,
                            CASE
                                WHEN {policy.GrowthFactor} <= 1 THEN {baseSeconds}
                                WHEN v.[NewCount] >= {counterCap} THEN {maxSeconds}
                                ELSE CASE
                                    WHEN {baseSeconds} * POWER(
                                        {policy.GrowthFactor},
                                        v.[NewCount] - {policy.MaxFailedAttempts}) > {maxSeconds}
                                    THEN {maxSeconds}
                                    ELSE CAST({baseSeconds} * POWER(
                                        {policy.GrowthFactor},
                                        v.[NewCount] - {policy.MaxFailedAttempts}) AS INT)
                                END
                            END,
                            {nowUtc})
                    END,
                    u.[UpdatedAtUtc] = {nowUtc}
                FROM [dbo].[Users] AS u
                CROSS APPLY (
                    SELECT CASE
                        WHEN u.[FailedLoginAttempts] >= {counterCap} THEN {counterCap}
                        ELSE u.[FailedLoginAttempts] + 1
                    END AS [NewCount]
                ) AS v
                WHERE u.[Id] = {userId};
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
            // Solo se escribe si hay estado que reiniciar: un login limpio no debe
            // tocar la fila ni alterar UpdatedAtUtc. Sigue siendo una única sentencia
            // atómica, por lo que no compite con el incremento de fallos.
            await _dbContext.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE [dbo].[Users]
                SET
                    [FailedLoginAttempts] = 0,
                    [LockoutEndUtc] = NULL,
                    [UpdatedAtUtc] = {nowUtc}
                WHERE [Id] = {userId}
                  AND ([FailedLoginAttempts] <> 0 OR [LockoutEndUtc] IS NOT NULL);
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
    /// Calcula el contador máximo que se persiste. Es el punto en el que la duración
    /// alcanza el tope: <c>baseSeconds * GrowthFactor^exponente &gt;= maxSeconds</c>.
    /// Acotar el contador aquí evita que el exponente de <c>POWER</c> crezca sin límite
    /// y que la suma del contador desborde <c>int</c>.
    /// </summary>
    private static int ComputeCounterCap(LoginLockoutPolicy policy, int baseSeconds, int maxSeconds)
    {
        if (policy.GrowthFactor <= 1.0)
        {
            // Sin crecimiento la duración siempre es la base; basta con no desbordar int.
            return int.MaxValue - 1;
        }

        double saturationExponent = Math.Ceiling(
            Math.Log((double)maxSeconds / baseSeconds) / Math.Log(policy.GrowthFactor));

        long saturationCount = (long)policy.MaxFailedAttempts + Math.Max(0L, (long)saturationExponent);
        return (int)Math.Min(int.MaxValue - 1, Math.Max(1L, saturationCount));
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
