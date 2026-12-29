using Pos.Domain.Entities;
using Pos.Domain.Models;

namespace Pos.Domain.Interfaces;

public interface IPurchaseOrderRepository
{
    Task AddAsync(PurchaseOrder order, CancellationToken cancellationToken = default);
    Task<PurchaseOrder?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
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
