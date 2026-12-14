namespace Pos.Application.Common.Interfaces;

/// <summary>
/// Puerto para ejecutar varias operaciones de persistencia dentro de una única
/// transacción de base de datos, sin que Application conozca EF Core.
/// </summary>
public interface ITransactionManager
{
    /// <summary>
    /// Ejecuta <paramref name="operation"/> dentro de una transacción y la confirma
    /// solo si la operación termina correctamente. La implementación respeta la
    /// estrategia de reintentos del proveedor: si hay un fallo transitorio, la
    /// transacción completa se reintenta como una unidad.
    /// </summary>
    Task<T> ExecuteInTransactionAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken = default);
}
