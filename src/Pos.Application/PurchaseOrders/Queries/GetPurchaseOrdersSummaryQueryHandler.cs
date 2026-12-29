using Pos.Application.Common.Interfaces;
using Pos.Application.PurchaseOrders.DTOs;
using Pos.Domain.Interfaces;
using Pos.Domain.Models;

namespace Pos.Application.PurchaseOrders.Queries;

/// <summary>
/// Handler del resumen agregado de Órdenes de Compra.
/// Delega en una única consulta agrupada del repositorio. Sin caché.
/// </summary>
public class GetPurchaseOrdersSummaryQueryHandler
    : IQueryHandler<GetPurchaseOrdersSummaryQuery, PurchaseOrderSummaryDto>
{
    private readonly IPurchaseOrderRepository _orderRepository;

    public GetPurchaseOrdersSummaryQueryHandler(IPurchaseOrderRepository orderRepository)
    {
        _orderRepository = orderRepository ?? throw new ArgumentNullException(nameof(orderRepository));
    }

    public async Task<PurchaseOrderSummaryDto> HandleAsync(
        GetPurchaseOrdersSummaryQuery request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        PurchaseOrderSummary summary = await _orderRepository.GetSummaryAsync(cancellationToken);

        return new PurchaseOrderSummaryDto(
            summary.Total,
            summary.Draft,
            summary.Sent,
            summary.PartiallyReceived,
            summary.Received,
            summary.Cancelled);
    }
}
