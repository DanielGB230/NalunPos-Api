using FluentValidation;
using Pos.Application.Common.Validation;

namespace Pos.Application.Inventory.Queries;

public class GetInventoryMovementsQueryValidator : AbstractValidator<GetInventoryMovementsQuery>
{
    public GetInventoryMovementsQueryValidator()
    {
        RuleFor(x => x.PageNumber)
            .ApplyPageNumberRule()
            .WithErrorCode(InventoryQueryErrorCodes.PageNumberOutOfRange);

        RuleFor(x => x.PageSize)
            .ApplyPageSizeRule()
            .WithErrorCode(InventoryQueryErrorCodes.PageSizeOutOfRange);

        RuleFor(x => x.CreatedFrom).ApplyUtcInstantRule();
        RuleFor(x => x.CreatedTo).ApplyUtcInstantRule();

        RuleFor(x => x.CreatedTo)
            .Must((query, createdTo) =>
                !query.CreatedFrom.HasValue ||
                !createdTo.HasValue ||
                query.CreatedFrom.Value <= createdTo.Value)
            .WithMessage("createdFrom debe ser menor o igual que createdTo.")
            .WithErrorCode(InventoryQueryErrorCodes.InvalidDateRange);

        RuleFor(x => x.MovementType)
            .Must(movementType => !movementType.HasValue || Enum.IsDefined(movementType.Value))
            .WithMessage("El tipo de movimiento no es válido.")
            .WithErrorCode(InventoryQueryErrorCodes.InvalidMovementType);
    }
}
