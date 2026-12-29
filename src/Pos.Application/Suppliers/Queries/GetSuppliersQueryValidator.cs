using FluentValidation;
using Pos.Application.Common.Validation;

namespace Pos.Application.Suppliers.Queries;

/// <summary>
/// Validador explícito del listado de Proveedores. Los límites se rechazan con 400 y un
/// <c>code</c> estable; nunca se recortan en silencio.
/// </summary>
public class GetSuppliersQueryValidator : AbstractValidator<GetSuppliersQuery>
{
    /// <summary>Código estable para <c>pageNumber</c> fuera del rango permitido.</summary>
    public const string PageNumberOutOfRangeCode = "Supplier.PageNumberOutOfRange";

    /// <summary>Código estable para <c>pageSize</c> fuera del rango permitido.</summary>
    public const string PageSizeOutOfRangeCode = "Supplier.PageSizeOutOfRange";

    /// <summary>Código estable para <c>searchTerm</c> por encima del máximo permitido.</summary>
    public const string SearchTermTooLongCode = "Supplier.SearchTermTooLong";

    /// <summary>Longitud máxima admitida para <c>searchTerm</c>.</summary>
    public const int MaxSearchTermLength = 100;

    public GetSuppliersQueryValidator()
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
    }
}
