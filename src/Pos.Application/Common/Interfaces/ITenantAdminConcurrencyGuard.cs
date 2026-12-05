namespace Pos.Application.Common.Interfaces;

/// <summary>
/// Serializa las operaciones administrativas que pueden dejar a un tenant sin ningún
/// <c>TenantAdmin</c> activo (degradación de rol o desactivación de usuario).
/// </summary>
/// <remarks>
/// La comprobación del último administrador es un invariante de negocio que no puede
/// resolverse con una lectura seguida de una escritura: dos peticiones concurrentes pueden
/// leer el mismo conteo y confirmar ambas. La implementación debe adquirir un bloqueo
/// exclusivo por tenant antes de leer el conteo y mantenerlo hasta confirmar la escritura.
/// </remarks>
public interface ITenantAdminConcurrencyGuard
{
    /// <summary>
    /// Adquiere el bloqueo exclusivo del tenant y abre la transacción que debe confirmarse
    /// con <see cref="ITenantAdminConcurrencyGuardScope.CommitAsync"/>.
    /// </summary>
    Task<ITenantAdminConcurrencyGuardScope> AcquireAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Ámbito de exclusión mutua adquirido por <see cref="ITenantAdminConcurrencyGuard"/>.
/// Si se libera sin confirmar, la transacción se revierte.
/// </summary>
public interface ITenantAdminConcurrencyGuardScope : IAsyncDisposable
{
    /// <summary>
    /// Confirma los cambios realizados dentro del ámbito y libera el bloqueo exclusivo.
    /// </summary>
    Task CommitAsync(CancellationToken cancellationToken = default);
}
