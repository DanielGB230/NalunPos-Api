using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Pos.Api.Extensions;

/// <summary>
/// Documenta en OpenAPI la semántica de los filtros del listado de Proveedores.
/// </summary>
/// <remarks>
/// El proyecto no genera comentarios XML en el documento OpenAPI, por lo que las
/// descripciones de los parámetros de query se declaran aquí de forma determinista.
/// </remarks>
internal sealed class SupplierListQueryParametersOperationTransformer : IOpenApiOperationTransformer
{
    private static readonly Dictionary<string, string> s_descriptions =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["SearchTerm"] =
                "Término de búsqueda por nombre, TaxId, contacto o correo (máximo 100 caracteres). " +
                "Los caracteres %, _ y [ se buscan literalmente.",
            ["IsActive"] =
                "Estado exacto del proveedor: true (activos) o false (inactivos).",
            ["PageNumber"] =
                "Página solicitada (>= 1). Fuera de rango devuelve 400 con code Supplier.PageNumberOutOfRange.",
            ["PageSize"] =
                "Tamaño de página entre 1 y 100. Fuera de rango devuelve 400 con code Supplier.PageSizeOutOfRange."
        };

    public Task TransformAsync(
        OpenApiOperation operation,
        OpenApiOperationTransformerContext context,
        CancellationToken cancellationToken)
    {
        if (!IsGetSuppliers(context.Description) || operation.Parameters is null)
        {
            return Task.CompletedTask;
        }

        foreach (IOpenApiParameter parameter in operation.Parameters)
        {
            if (parameter.Name is not null &&
                s_descriptions.TryGetValue(parameter.Name, out string? description))
            {
                parameter.Description = description;
            }
        }

        return Task.CompletedTask;
    }

    private static bool IsGetSuppliers(ApiDescription description)
    {
        return description.ActionDescriptor is ControllerActionDescriptor controllerAction
               && string.Equals(controllerAction.ControllerName, "Suppliers", StringComparison.Ordinal)
               && string.Equals(controllerAction.ActionName, "GetSuppliers", StringComparison.Ordinal)
               && string.Equals(description.HttpMethod, "GET", StringComparison.OrdinalIgnoreCase);
    }
}
