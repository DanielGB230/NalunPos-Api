namespace Pos.Application.Common.Authentication;

/// <summary>
/// Política configurable de bloqueo progresivo por cuenta.
/// El bloqueo se activa al alcanzar <see cref="MaxFailedAttempts"/> fallos consecutivos;
/// cada fallo adicional multiplica la duración por <see cref="GrowthFactor"/>, con un
/// tope en <see cref="MaxLockoutDuration"/> que acota el daño de un bloqueo malicioso (DoS).
/// </summary>
public sealed record LoginLockoutPolicy(
    int MaxFailedAttempts,
    TimeSpan BaseLockoutDuration,
    double GrowthFactor,
    TimeSpan MaxLockoutDuration);
