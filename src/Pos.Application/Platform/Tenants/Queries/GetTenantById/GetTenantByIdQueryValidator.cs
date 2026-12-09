using FluentValidation;
using Pos.Application.Common.Validation;

namespace Pos.Application.Platform.Tenants.Queries.GetTenantById;

/// <summary>
/// Validador de la consulta de Tenant por identificador.
/// </summary>
public class GetTenantByIdQueryValidator : AbstractValidator<GetTenantByIdQuery>
{
    public GetTenantByIdQueryValidator()
    {
        RuleFor(x => x.Id).ApplyRequiredIdRule();
    }
}
