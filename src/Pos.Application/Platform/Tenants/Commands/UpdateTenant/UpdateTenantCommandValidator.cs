using FluentValidation;

namespace Pos.Application.Platform.Tenants.Commands.UpdateTenant;

/// <summary>
/// Validador del comando de actualización del nombre comercial de un Tenant.
/// </summary>
public class UpdateTenantCommandValidator : AbstractValidator<UpdateTenantCommand>
{
    public UpdateTenantCommandValidator()
    {
        RuleFor(x => x.Id)
            .NotEmpty()
            .WithMessage("El ID del tenant es requerido.");

        RuleFor(x => x.Name)
            .NotEmpty()
            .WithMessage("El nombre del tenant es requerido.")
            .MaximumLength(200)
            .WithMessage("El nombre del tenant no puede superar los 200 caracteres.");
    }
}
