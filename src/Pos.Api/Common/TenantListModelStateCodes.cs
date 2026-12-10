using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Pos.Api.Contracts.Requests;
using Pos.Application.Platform.Tenants.Queries.GetTenants;

namespace Pos.Api.Common;

/// <summary>
/// Traduce los errores de enlace de los enums del listado de Tenants a los códigos
/// estables del contrato (<c>Tenant.StatusInvalid</c> / <c>Tenant.SortInvalid</c>).
/// </summary>
/// <remarks>
/// <c>[ApiController]</c> devuelve 400 automático cuando un enum de query no se puede
/// enlazar, pero ese ProblemDetails no incluye <c>code</c>. Este mapeo se limita a la
/// acción <c>TenantsController.GetTenants</c> para no alterar el resto de endpoints.
/// Los valores numéricos no definidos (por ejemplo <c>status=99</c>) sí se enlazan y los
/// rechaza <c>GetTenantsQueryValidator</c> con el mismo código.
/// </remarks>
public static class TenantListModelStateCodes
{
    public static string? Resolve(ActionDescriptor? actionDescriptor, ModelStateDictionary modelState)
    {
        ArgumentNullException.ThrowIfNull(modelState);

        if (actionDescriptor is not ControllerActionDescriptor action ||
            !string.Equals(action.ControllerName, "Tenants", StringComparison.Ordinal) ||
            !string.Equals(action.ActionName, "GetTenants", StringComparison.Ordinal))
        {
            return null;
        }

        if (HasErrorForProperty(modelState, nameof(GetTenantsRequest.Status)))
        {
            return GetTenantsQueryValidator.StatusInvalidCode;
        }

        if (HasErrorForProperty(modelState, nameof(GetTenantsRequest.Sort)))
        {
            return GetTenantsQueryValidator.SortInvalidCode;
        }

        return null;
    }

    private static bool HasErrorForProperty(ModelStateDictionary modelState, string propertyName)
    {
        return modelState.Any(entry =>
            entry.Value is not null &&
            entry.Value.Errors.Count > 0 &&
            (string.Equals(entry.Key, propertyName, StringComparison.OrdinalIgnoreCase) ||
             entry.Key.EndsWith($".{propertyName}", StringComparison.OrdinalIgnoreCase)));
    }
}
