using Pos.Application.Common.Authentication;

namespace Pos.Application.Common.Interfaces;

/// <summary>
/// Puerto de persistencia atómica del bloqueo progresivo por cuenta.
/// Implementado en Infrastructure con una única sentencia SQL que incrementa el contador
/// y calcula el fin de bloqueo bajo el mismo lock de fila, evitando condiciones de carrera.
/// </summary>
public interface ILoginLockoutStore
{
    /// <summary>
    /// Incrementa el contador de fallos y, si alcanza el umbral, fija el fin de bloqueo.
    /// Debe invocarse solamente cuando la cuenta no está bloqueada en el instante actual.
    /// </summary>
    Task RegisterFailedAttemptAsync(
        Guid userId,
        Guid? tenantId,
        LoginLockoutPolicy policy,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Reinicia contador y fin de bloqueo tras un inicio de sesión exitoso.
    /// </summary>
    Task ResetAsync(Guid userId, CancellationToken cancellationToken = default);
}
