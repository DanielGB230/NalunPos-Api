using FluentValidation;
using Pos.Application.Common.Validation;

namespace Pos.Application.Inventory.Queries;

public class GetInventoryStockQueryValidator : AbstractValidator<GetInventoryStockQuery>
{
    public GetInventoryStockQueryValidator()
    {
        RuleFor(x => x.PageNumber)
            .ApplyPageNumberRule()
            .WithErrorCode(InventoryQueryErrorCodes.PageNumberOutOfRange);

        RuleFor(x => x.PageSize)
            .ApplyPageSizeRule()
            .WithErrorCode(InventoryQueryErrorCodes.PageSizeOutOfRange);

        RuleFor(x => x.SearchTerm)
            .MaximumLength(InventoryQueryErrorCodes.MaxSearchTermLength)
            .WithMessage($"El término de búsqueda no puede superar los {InventoryQueryErrorCodes.MaxSearchTermLength} caracteres.")
            .WithErrorCode(InventoryQueryErrorCodes.SearchTermTooLong);
    }
}
