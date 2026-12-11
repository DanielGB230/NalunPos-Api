using Pos.Application.Common.Attributes;
using Pos.Application.Common.Authorization;
using Pos.Application.Common.Interfaces;
using Pos.Application.Common.Models;
using Pos.Application.Inventory.DTOs;
using Pos.Domain.Common;
using Pos.Domain.Interfaces;

namespace Pos.Application.Inventory.Queries;

[HasPermission(Permissions.Inventory.View)]
public record GetInventoryStockQuery(
    Guid? WarehouseId = null,
    string? SearchTerm = null,
    bool LowStockOnly = false,
    int PageNumber = 1,
    int PageSize = 20) : IQuery<Result<PagedResult<InventoryStockItemDto>>>;

public class GetInventoryStockQueryHandler
    : IQueryHandler<GetInventoryStockQuery, Result<PagedResult<InventoryStockItemDto>>>
{
    private readonly IStockLevelRepository _stockLevelRepository;

    public GetInventoryStockQueryHandler(IStockLevelRepository stockLevelRepository)
    {
        _stockLevelRepository = stockLevelRepository
            ?? throw new ArgumentNullException(nameof(stockLevelRepository));
    }

    public async Task<Result<PagedResult<InventoryStockItemDto>>> HandleAsync(
        GetInventoryStockQuery request,
        CancellationToken cancellationToken)
    {
        var (items, totalCount) = await _stockLevelRepository.GetDetailedPagedAsync(
            request.WarehouseId,
            request.SearchTerm,
            request.LowStockOnly,
            request.PageNumber,
            request.PageSize,
            cancellationToken);

        var dtos = items
            .Select(item => InventoryStockItemDto.FromProjection(
                item.StockLevel,
                item.Product,
                item.Warehouse))
            .ToList();

        return Result.Ok(new PagedResult<InventoryStockItemDto>(
            dtos,
            request.PageNumber,
            request.PageSize,
            totalCount));
    }
}
