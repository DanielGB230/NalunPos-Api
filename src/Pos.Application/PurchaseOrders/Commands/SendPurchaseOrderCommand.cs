using Pos.Application.Common.Attributes;
using Pos.Application.Common.Authorization;
using Pos.Application.Common.Interfaces;
using Pos.Application.PurchaseOrders.DTOs;
using Pos.Domain.Common;
using Pos.Domain.Exceptions;
using Pos.Domain.Interfaces;

namespace Pos.Application.PurchaseOrders.Commands;

[RequiresTenant]
[HasPermission(Permissions.PurchaseOrders.Send)]
public record SendPurchaseOrderCommand(Guid PurchaseOrderId) : ICommand<Result<PurchaseOrderDto>>;

public class SendPurchaseOrderCommandHandler : ICommandHandler<SendPurchaseOrderCommand, Result<PurchaseOrderDto>>
{
    private readonly IPurchaseOrderRepository _orderRepository;
    private readonly ISupplierRepository _supplierRepository;
    private readonly IWarehouseRepository _warehouseRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;

    public SendPurchaseOrderCommandHandler(
        IPurchaseOrderRepository orderRepository,
        ISupplierRepository supplierRepository,
        IWarehouseRepository warehouseRepository,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider)
    {
        _orderRepository = orderRepository ?? throw new ArgumentNullException(nameof(orderRepository));
        _supplierRepository = supplierRepository ?? throw new ArgumentNullException(nameof(supplierRepository));
        _warehouseRepository = warehouseRepository ?? throw new ArgumentNullException(nameof(warehouseRepository));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task<Result<PurchaseOrderDto>> HandleAsync(SendPurchaseOrderCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var order = await _orderRepository.GetByIdAsync(command.PurchaseOrderId, cancellationToken);
        if (order is null)
            return Result.Fail<PurchaseOrderDto>(DomainError.NotFound("PurchaseOrder.NotFound", $"No se encontró la orden con ID '{command.PurchaseOrderId}'."));

        try
        {
            order.Send(_timeProvider);
        }
        catch (DomainException ex)
        {
            return Result.Fail<PurchaseOrderDto>(DomainError.Conflict("PurchaseOrder.InvalidState", ex.Message));
        }

        _orderRepository.Update(order);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        var supplier = await _supplierRepository.GetByIdAsync(order.SupplierId, cancellationToken);
        var warehouse = await _warehouseRepository.GetByIdAsync(order.WarehouseId, cancellationToken);

        return Result.Ok(PurchaseOrderDto.FromEntity(
            order,
            supplier?.Name ?? string.Empty,
            warehouse?.Name ?? string.Empty));
    }
}
