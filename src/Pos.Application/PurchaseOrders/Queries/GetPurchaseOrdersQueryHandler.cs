using Pos.Application.Common.Interfaces;
using Pos.Application.Common.Models;
using Pos.Application.PurchaseOrders.DTOs;
using Pos.Domain.Common;
using Pos.Domain.Interfaces;
using Pos.Domain.Models;

namespace Pos.Application.PurchaseOrders.Queries;

public class GetPurchaseOrdersQueryHandler
    : IQueryHandler<GetPurchaseOrdersQuery, Result<PagedResult<PurchaseOrderDto>>>
{
    private readonly IPurchaseOrderRepository _orderRepository;

    public GetPurchaseOrdersQueryHandler(IPurchaseOrderRepository orderRepository)
        => _orderRepository = orderRepository ?? throw new ArgumentNullException(nameof(orderRepository));

    public async Task<Result<PagedResult<PurchaseOrderDto>>> HandleAsync(
        GetPurchaseOrdersQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var filter = new PurchaseOrderListFilter(
            query.PageNumber,
            query.PageSize,
            query.SearchTerm,
            query.Status,
            query.SupplierId,
            query.WarehouseId,
            query.CreatedFrom,
            query.CreatedTo);

        var (items, totalCount) = await _orderRepository.GetPagedAsync(filter, cancellationToken);

        var dtos = items
            .Select(item => PurchaseOrderDto.FromEntity(item.Order, item.SupplierName, item.WarehouseName))
            .ToList();

        var pagedResult = new PagedResult<PurchaseOrderDto>(
            dtos,
            query.PageNumber,
            query.PageSize,
            totalCount);

        return Result.Ok(pagedResult);
    }
}
