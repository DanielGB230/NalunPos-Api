namespace Pos.Application.Common.Interfaces;

/// <summary>
/// Puerto para generar SKUs automáticos por tenant de forma atómica.
/// La implementación concreta reserva el siguiente valor de la secuencia en la
/// misma transacción que la creación del producto.
/// </summary>
public interface ISkuGenerator
{
    /// <summary>
    /// Reserva el siguiente valor de la secuencia de SKUs del tenant y lo devuelve
    /// con el formato de producto (por ejemplo, <c>PRD-000001</c>).
    /// </summary>
    Task<string> GenerateNextAsync(Guid tenantId, CancellationToken cancellationToken = default);
}
