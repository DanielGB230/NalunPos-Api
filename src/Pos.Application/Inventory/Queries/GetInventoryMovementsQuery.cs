using Pos.Application.Common.Attributes;
using Pos.Application.Common.Authorization;
using Pos.Application.Common.Interfaces;
using Pos.Application.Common.Models;
using Pos.Application.Inventory.DTOs;
using Pos.Domain.Common;
using Pos.Domain.Enums;
using Pos.Domain.Interfaces;

namespace Pos.Application.Inventory.Queries;

[HasPermission(Permissions.Inventory.View)]
public record GetInventoryMovementsQuery(
    Guid? ProductId = null,
    Guid? WarehouseId = null,
    InventoryMovementType? MovementType = null,
    DateTime? CreatedFrom = null,
    DateTime? CreatedTo = null,
    int PageNumber = 1,
    int PageSize = 20) : IQuery<Result<PagedResult<InventoryMovementItemDto>>>;

public class GetInventoryMovementsQueryHandler
    : IQueryHandler<GetInventoryMovementsQuery, Result<PagedResult<InventoryMovementItemDto>>>
{
    private readonly IInventoryRepository _inventoryRepository;

    public GetInventoryMovementsQueryHandler(IInventoryRepository inventoryRepository)
    {
        _inventoryRepository = inventoryRepository
            ?? throw new ArgumentNullException(nameof(inventoryRepository));
    }

    public async Task<Result<PagedResult<InventoryMovementItemDto>>> HandleAsync(
        GetInventoryMovementsQuery request,
        CancellationToken cancellationToken)
    {
        var (items, totalCount) = await _inventoryRepository.GetDetailedMovementsPagedAsync(
            request.ProductId,
            request.WarehouseId,
            request.MovementType,
            request.CreatedFrom,
            request.CreatedTo,
            request.PageNumber,
            request.PageSize,
            cancellationToken);

        var dtos = items
            .Select(item => InventoryMovementItemDto.FromProjection(
                item.Movement,
                item.Product,
                item.Warehouse))
            .ToList();

        return Result.Ok(new PagedResult<InventoryMovementItemDto>(
            dtos,
            request.PageNumber,
            request.PageSize,
            totalCount));
    }
}
