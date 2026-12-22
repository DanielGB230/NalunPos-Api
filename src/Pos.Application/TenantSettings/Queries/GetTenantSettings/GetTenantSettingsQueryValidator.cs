using FluentValidation;

namespace Pos.Application.TenantSettings.Queries.GetTenantSettings;

/// <summary>
/// Validador de <see cref="GetTenantSettingsQuery"/>. Sin parámetros de entrada.
/// </summary>
public class GetTenantSettingsQueryValidator : AbstractValidator<GetTenantSettingsQuery>
{
    public GetTenantSettingsQueryValidator()
    {
        // Sin reglas: la query no tiene parámetros; el tenant se resuelve del token.
    }
}
