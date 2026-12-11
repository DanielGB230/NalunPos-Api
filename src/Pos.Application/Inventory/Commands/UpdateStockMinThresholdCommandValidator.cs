using FluentValidation;

namespace Pos.Application.Inventory.Commands;

public class UpdateStockMinThresholdCommandValidator : AbstractValidator<UpdateStockMinThresholdCommand>
{
    public UpdateStockMinThresholdCommandValidator()
    {
        RuleFor(x => x.StockLevelId)
            .NotEmpty()
            .WithMessage("El identificador del nivel de stock es requerido.")
            .WithErrorCode("StockLevel.Required");

        RuleFor(x => x.MinStockThreshold)
            .GreaterThanOrEqualTo(0)
            .WithMessage("El umbral mínimo de stock debe ser mayor o igual a cero.")
            .WithErrorCode("StockLevel.InvalidMinThreshold");
    }
}
