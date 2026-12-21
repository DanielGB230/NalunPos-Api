using FluentValidation;

namespace Pos.Application.Categories.Queries;

/// <summary>
/// Validador de <see cref="GetCategoriesSummaryQuery"/>.
/// No hay campos de entrada que validar: el mes se resuelve con el reloj del sistema.
/// </summary>
public class GetCategoriesSummaryQueryValidator : AbstractValidator<GetCategoriesSummaryQuery>
{
    public GetCategoriesSummaryQueryValidator()
    {
        // Sin reglas: la query no tiene parámetros.
    }
}
