using FluentValidation;
using Pos.Application.Common.Validation;

namespace Pos.Application.PurchaseOrders.Queries;

/// <summary>
/// Validador explícito del listado de Órdenes de Compra. Los límites se rechazan con 400 y un
/// <c>code</c> estable; nunca se recortan en silencio.
/// </summary>
public class GetPurchaseOrdersQueryValidator : AbstractValidator<GetPurchaseOrdersQuery>
{
    /// <summary>Código estable para <c>pageNumber</c> fuera del rango permitido.</summary>
    public const string PageNumberOutOfRangeCode = "PurchaseOrder.PageNumberOutOfRange";

    /// <summary>Código estable para <c>pageSize</c> fuera del rango permitido.</summary>
    public const string PageSizeOutOfRangeCode = "PurchaseOrder.PageSizeOutOfRange";

    /// <summary>Código estable para <c>searchTerm</c> por encima del máximo permitido.</summary>
    public const string SearchTermTooLongCode = "PurchaseOrder.SearchTermTooLong";

    /// <summary>Código estable para un rango de fechas incoherente.</summary>
    public const string InvalidDateRangeCode = "PurchaseOrder.InvalidDateRange";

    /// <summary>Longitud máxima admitida para <c>searchTerm</c>.</summary>
    public const int MaxSearchTermLength = 100;

    public GetPurchaseOrdersQueryValidator()
    {
        RuleFor(x => x.PageNumber)
            .ApplyPageNumberRule()
            .WithErrorCode(PageNumberOutOfRangeCode);

        RuleFor(x => x.PageSize)
            .ApplyPageSizeRule()
            .WithErrorCode(PageSizeOutOfRangeCode);

        RuleFor(x => x.SearchTerm)
            .MaximumLength(MaxSearchTermLength)
            .WithMessage($"El término de búsqueda no puede superar los {MaxSearchTermLength} caracteres.")
            .WithErrorCode(SearchTermTooLongCode);

        // createdFrom/createdTo deben ser instantes UTC con offset explícito (DateRange.OffsetRequired).
        RuleFor(x => x.CreatedFrom).ApplyUtcInstantRule();
        RuleFor(x => x.CreatedTo).ApplyUtcInstantRule();

        // El rango es [createdFrom, createdTo): vacío solo si from == to.
        RuleFor(x => x.CreatedTo)
            .Must((query, createdTo) =>
                !query.CreatedFrom.HasValue ||
                !createdTo.HasValue ||
                query.CreatedFrom.Value <= createdTo.Value)
            .WithMessage("createdFrom debe ser menor o igual que createdTo.")
            .WithErrorCode(InvalidDateRangeCode);
    }
}
