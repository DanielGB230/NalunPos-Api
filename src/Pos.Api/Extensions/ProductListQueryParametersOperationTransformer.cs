using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Pos.Api.Extensions;

/// <summary>
/// Documenta en OpenAPI la semántica de los filtros del listado de Productos.
/// </summary>
/// <remarks>
/// El proyecto no genera comentarios XML en el documento OpenAPI, por lo que las
/// descripciones de los parámetros de query se declaran aquí de forma determinista.
/// El rango de fechas es <c>[createdFrom, createdTo)</c>: <c>createdFrom</c> es inclusivo y
/// <c>createdTo</c> es EXCLUSIVO.
/// </remarks>
internal sealed class ProductListQueryParametersOperationTransformer : IOpenApiOperationTransformer
{
    private static readonly Dictionary<string, string> s_descriptions =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["SearchTerm"] =
                "Término de búsqueda por nombre, SKU, descripción o marca (máximo 100 caracteres). " +
                "Los caracteres % y _ se buscan literalmente.",
            ["CategoryId"] =
                "Categoría exacta del producto.",
            ["IsActive"] =
                "Estado exacto del producto: true (activos) o false (inactivos).",
            ["CreatedFrom"] =
                "Límite inferior inclusivo del rango de creación: CreatedAtUtc >= createdFrom. " +
                "Instante UTC con offset explícito (por ejemplo, 2026-01-01T00:00:00Z).",
            ["CreatedTo"] =
                "Límite superior EXCLUSIVO del rango de creación: CreatedAtUtc < createdTo. " +
                "Instante UTC con offset explícito (por ejemplo, 2026-02-01T00:00:00Z). " +
                "Para un día local completo, envía el inicio del día siguiente. " +
                "Si createdFrom > createdTo devuelve 400 con code Product.InvalidDateRange.",
            ["PageNumber"] =
                "Página solicitada (>= 1). Fuera de rango devuelve 400 con code Product.PageNumberOutOfRange.",
            ["PageSize"] =
                "Tamaño de página entre 1 y 100. Fuera de rango devuelve 400 con code Product.PageSizeOutOfRange."
        };

    public Task TransformAsync(
        OpenApiOperation operation,
        OpenApiOperationTransformerContext context,
        CancellationToken cancellationToken)
    {
        if (!IsGetProducts(context.Description) || operation.Parameters is null)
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

    private static bool IsGetProducts(ApiDescription description)
    {
        return description.ActionDescriptor is ControllerActionDescriptor controllerAction
               && string.Equals(controllerAction.ControllerName, "Products", StringComparison.Ordinal)
               && string.Equals(controllerAction.ActionName, "GetProducts", StringComparison.Ordinal)
               && string.Equals(description.HttpMethod, "GET", StringComparison.OrdinalIgnoreCase);
    }
}
