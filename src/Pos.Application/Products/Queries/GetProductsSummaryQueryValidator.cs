using FluentValidation;

namespace Pos.Application.Products.Queries;

/// <summary>
/// Validador de <see cref="GetProductsSummaryQuery"/>.
/// No hay campos de entrada que validar.
/// </summary>
public class GetProductsSummaryQueryValidator : AbstractValidator<GetProductsSummaryQuery>
{
    public GetProductsSummaryQueryValidator()
    {
        // Sin reglas: la query no tiene parámetros.
    }
}
