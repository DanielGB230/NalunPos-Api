namespace Pos.Application.Common.Interfaces;

/// <summary>
/// Puerto para ejecutar varias operaciones de persistencia dentro de una única
/// transacción de base de datos, sin que Application conozca EF Core.
/// </summary>
public interface ITransactionManager
{
    /// <summary>
    /// Ejecuta <paramref name="operation"/> dentro de una transacción y la confirma
    /// solo si la operación devuelve un resultado exitoso. Si devuelve un
    /// <c>Result</c> fallido, la transacción se revierte completa. La
    /// implementación respeta la estrategia de reintentos del proveedor: si hay un
    /// fallo transitorio antes de confirmar, la transacción completa se reintenta como
    /// una unidad con el seguimiento de cambios limpio; si falla la confirmación, no se
    /// reintenta para evitar escrituras duplicadas.
    /// </summary>
    Task<T> ExecuteInTransactionAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken = default);
}
