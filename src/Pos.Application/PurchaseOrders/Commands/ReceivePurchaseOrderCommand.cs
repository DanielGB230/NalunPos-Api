using Pos.Application.Common.Attributes;
using Pos.Application.Common.Authorization;
using Pos.Application.Common.Interfaces;
using Pos.Application.PurchaseOrders.DTOs;
using Pos.Domain.Common;

namespace Pos.Application.PurchaseOrders.Commands;

[RequiresTenant]
[HasPermission(Permissions.PurchaseOrders.Receive)]
public record ReceivePurchaseOrderCommand(
    Guid PurchaseOrderId,
    List<ReceivePurchaseOrderLineDto> ReceivedLines
) : ICommand<Result<PurchaseOrderDto>>;
