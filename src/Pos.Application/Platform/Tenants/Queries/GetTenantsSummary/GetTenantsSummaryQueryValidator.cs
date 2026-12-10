using FluentValidation;

namespace Pos.Application.Platform.Tenants.Queries.GetTenantsSummary;

/// <summary>
/// Validador de <see cref="GetTenantsSummaryQuery"/>.
/// No hay campos de entrada que validar: el mes se resuelve con el reloj del sistema.
/// </summary>
public class GetTenantsSummaryQueryValidator : AbstractValidator<GetTenantsSummaryQuery>
{
    public GetTenantsSummaryQueryValidator()
    {
        // Sin reglas: la query no tiene parámetros.
    }
}
