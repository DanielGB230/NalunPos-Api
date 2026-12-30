using Pos.Application.Common.Interfaces;
using Pos.Application.PurchaseOrders.DTOs;
using Pos.Domain.Common;
using Pos.Domain.Exceptions;
using Pos.Domain.Interfaces;
using Pos.Domain.Models;

namespace Pos.Application.PurchaseOrders.Commands;

public class SendPurchaseOrderCommandHandler : ICommandHandler<SendPurchaseOrderCommand, Result<PurchaseOrderDto>>
{
    private readonly IPurchaseOrderRepository _orderRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;

    public SendPurchaseOrderCommandHandler(
        IPurchaseOrderRepository orderRepository,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider)
    {
        _orderRepository = orderRepository ?? throw new ArgumentNullException(nameof(orderRepository));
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

        var savedOrder = await _orderRepository.GetEntryByIdAsync(order.Id, cancellationToken);
        if (savedOrder is null)
        {
            return Result.Fail<PurchaseOrderDto>(DomainError.Failure(
                "PurchaseOrder.ReadBackFailed",
                $"No se pudo leer la orden de compra guardada con ID '{order.Id}'."));
        }

        return Result.Ok(PurchaseOrderDto.FromEntity(
            savedOrder.Order,
            savedOrder.SupplierName,
            savedOrder.WarehouseName));
    }
}
