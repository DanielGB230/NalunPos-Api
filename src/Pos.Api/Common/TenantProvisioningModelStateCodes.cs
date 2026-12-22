using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Pos.Api.Contracts.Requests;
using Pos.Application.Platform.Tenants.Commands.CreateTenant;

namespace Pos.Api.Common;

/// <summary>
/// Traduce el fallo de enlace por ausencia de <c>baseCurrency</c> en el alta de Tenants
/// al código estable <c>Tenant.BaseCurrencyRequired</c>.
/// </summary>
/// <remarks>
/// El contrato JSON estricto exige los parámetros no nullable del constructor; cuando el body
/// omite <c>baseCurrency</c>, <c>[ApiController]</c> devuelve 400 sin <c>code</c>. Este mapeo se
/// limita a <c>TenantsController.CreateTenant</c> para no alterar otros endpoints.
/// </remarks>
public static class TenantProvisioningModelStateCodes
{
    public static string? Resolve(ActionDescriptor? actionDescriptor, ModelStateDictionary modelState)
    {
        ArgumentNullException.ThrowIfNull(modelState);

        if (actionDescriptor is not ControllerActionDescriptor action ||
            !string.Equals(action.ControllerName, "Tenants", StringComparison.Ordinal) ||
            !string.Equals(action.ActionName, "CreateTenant", StringComparison.Ordinal))
        {
            return null;
        }

        const string propertyName = nameof(CreateTenantRequest.BaseCurrency);

        foreach (var entry in modelState)
        {
            if (entry.Value is null || entry.Value.Errors.Count == 0)
            {
                continue;
            }

            if (string.Equals(entry.Key, propertyName, StringComparison.OrdinalIgnoreCase) ||
                entry.Key.EndsWith($".{propertyName}", StringComparison.OrdinalIgnoreCase))
            {
                return CreateTenantCommandValidator.BaseCurrencyRequiredCode;
            }

            foreach (var error in entry.Value.Errors)
            {
                string combined = $"{error.ErrorMessage} {error.Exception?.Message}";
                if (combined.Contains(propertyName, StringComparison.OrdinalIgnoreCase))
                {
                    return CreateTenantCommandValidator.BaseCurrencyRequiredCode;
                }
            }
        }

        return null;
    }
}
