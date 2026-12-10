using FluentValidation;
using Pos.Application.Common.Validation;
using Pos.Domain.Enums;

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

    /// <summary>Código estable para un estado de tenant no reconocido.</summary>
    public const string StatusInvalidCode = "Tenant.StatusInvalid";

    /// <summary>Código estable para un orden de listado no reconocido.</summary>
    public const string SortInvalidCode = "Tenant.SortInvalid";

    /// <summary>Código estable para un rango de fechas incoherente.</summary>
    public const string InvalidDateRangeCode = "Tenant.InvalidDateRange";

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

        // El rango es [createdFrom, createdTo): vacío solo si from == to.
        RuleFor(x => x.CreatedTo)
            .Must((query, createdTo) =>
                !query.CreatedFrom.HasValue ||
                !createdTo.HasValue ||
                query.CreatedFrom.Value <= createdTo.Value)
            .WithMessage("createdFrom debe ser menor o igual que createdTo.")
            .WithErrorCode(InvalidDateRangeCode);

        // El binding acepta valores numéricos no definidos (por ejemplo status=99),
        // por lo que la pertenencia al enum se valida también aquí.
        RuleFor(x => x.Status)
            .Must(status => !status.HasValue || Enum.IsDefined(status.Value))
            .WithMessage("El estado del tenant no es válido.")
            .WithErrorCode(StatusInvalidCode);

        RuleFor(x => x.Sort)
            .Must(sort => Enum.IsDefined(sort))
            .WithMessage("El orden del listado no es válido.")
            .WithErrorCode(SortInvalidCode);
    }
}
