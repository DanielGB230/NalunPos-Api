using Pos.Application.Common.Attributes;
using Pos.Application.Common.Authorization;
using Pos.Application.Common.Interfaces;
using Pos.Domain.Common;
using Pos.Domain.Interfaces;

namespace Pos.Application.Inventory.Commands;

[RequiresTenant]
[HasPermission(Permissions.Inventory.AdjustStock)]
public record UpdateStockMinThresholdCommand(
    Guid StockLevelId,
    decimal MinStockThreshold) : ICommand<Result<bool>>;

public class UpdateStockMinThresholdCommandHandler
    : ICommandHandler<UpdateStockMinThresholdCommand, Result<bool>>
{
    private readonly IStockLevelRepository _stockLevelRepository;
    private readonly IUnitOfWork _unitOfWork;

    public UpdateStockMinThresholdCommandHandler(
        IStockLevelRepository stockLevelRepository,
        IUnitOfWork unitOfWork)
    {
        _stockLevelRepository = stockLevelRepository
            ?? throw new ArgumentNullException(nameof(stockLevelRepository));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
    }

    public async Task<Result<bool>> HandleAsync(
        UpdateStockMinThresholdCommand request,
        CancellationToken cancellationToken)
    {
        var stockLevel = await _stockLevelRepository.GetByIdAsync(
            request.StockLevelId,
            cancellationToken);

        if (stockLevel is null)
        {
            return Result.Fail<bool>(DomainError.NotFound(
                "StockLevel.NotFound",
                $"No se encontró el nivel de stock con el ID '{request.StockLevelId}'."));
        }

        stockLevel.SetMinStockThreshold(request.MinStockThreshold);
        _stockLevelRepository.Update(stockLevel);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result.Ok(true);
    }
}
