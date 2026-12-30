using Pos.Domain.Entities;
using Pos.Domain.Models;

namespace Pos.Domain.Interfaces;

public interface IPurchaseOrderRepository
{
    Task AddAsync(PurchaseOrder order, CancellationToken cancellationToken = default);
    Task<PurchaseOrder?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Obtiene una orden de compra por Id con sus líneas y los nombres de proveedor y almacén
    /// resueltos en la misma lectura del repositorio.
    /// </summary>
    /// <param name="id">Identificador de la orden de compra.</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    /// <returns>La entrada del listado, o <c>null</c> si la orden no existe o no es legible en el tenant actual.</returns>
    Task<PurchaseOrderListEntry?> GetEntryByIdAsync(Guid id, CancellationToken cancellationToken = default);

    Task<(IReadOnlyList<PurchaseOrderListEntry> Items, int TotalCount)> GetPagedAsync(
        PurchaseOrderListFilter filter,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Obtiene los contadores agregados de Órdenes de Compra del tenant actual en una sola consulta.
    /// </summary>
    /// <param name="cancellationToken">Token de cancelación.</param>
    Task<PurchaseOrderSummary> GetSummaryAsync(CancellationToken cancellationToken = default);

    void Update(PurchaseOrder order);
}
