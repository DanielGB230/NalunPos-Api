using FluentValidation;
using Pos.Application.Common.Validation;

namespace Pos.Application.Platform.Tenants.Queries.GetTenants;

/// <summary>
/// Validador explícito del listado de Tenants. Los límites se rechazan con 400 y un
/// <c>code</c> estable; nunca se recortan en silencio.
/// </summary>
public class GetTenantsQueryValidator : AbstractValidator<GetTenantsQuery>
{
    /// <summary>Código estable para <c>pageNumber</c> fuera del rango permitido.</summary>
    public const string PageNumberOutOfRangeCode = "Tenant.PageNumberOutOfRange";

    /// <summary>Código estable para <c>pageSize</c> fuera del rango permitido.</summary>
    public const string PageSizeOutOfRangeCode = "Tenant.PageSizeOutOfRange";

    /// <summary>Código estable para <c>searchTerm</c> por encima del máximo permitido.</summary>
    public const string SearchTermTooLongCode = "Tenant.SearchTermTooLong";

    /// <summary>Longitud máxima admitida para <c>searchTerm</c>.</summary>
    public const int MaxSearchTermLength = 100;

    public GetTenantsQueryValidator()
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
    }
}
