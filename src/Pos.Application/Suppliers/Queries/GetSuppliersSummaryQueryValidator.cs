using FluentValidation;

namespace Pos.Application.Suppliers.Queries;

/// <summary>
/// Validador de <see cref="GetSuppliersSummaryQuery"/>.
/// No hay campos de entrada que validar.
/// </summary>
public class GetSuppliersSummaryQueryValidator : AbstractValidator<GetSuppliersSummaryQuery>
{
    public GetSuppliersSummaryQueryValidator()
    {
        // Sin reglas: la query no tiene parámetros.
    }
}
