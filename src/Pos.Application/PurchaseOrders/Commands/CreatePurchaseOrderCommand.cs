using Pos.Application.Common.Attributes;
using Pos.Application.Common.Authorization;
using Pos.Application.Common.Interfaces;
using Pos.Application.PurchaseOrders.DTOs;
using Pos.Domain.Common;

namespace Pos.Application.PurchaseOrders.Commands;

[RequiresTenant]
[HasPermission(Permissions.PurchaseOrders.Create)]
public record CreatePurchaseOrderCommand(
    Guid SupplierId,
    Guid WarehouseId,
    string OrderNumber,
    List<CreatePurchaseOrderLineDto> Lines,
    string? Notes = null
) : ICommand<Result<PurchaseOrderDto>>;
