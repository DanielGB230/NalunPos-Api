using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Pos.Api.Extensions;

/// <summary>
/// Documenta en OpenAPI la semántica de los filtros del listado de Órdenes de Compra.
/// </summary>
/// <remarks>
/// El proyecto no genera comentarios XML en el documento OpenAPI, por lo que las
/// descripciones de los parámetros de query se declaran aquí de forma determinista.
/// El rango de fechas es <c>[createdFrom, createdTo)</c>: <c>createdFrom</c> es inclusivo y
/// <c>createdTo</c> es EXCLUSIVO.
/// </remarks>
internal sealed class PurchaseOrderListQueryParametersOperationTransformer : IOpenApiOperationTransformer
{
    private static readonly Dictionary<string, string> s_descriptions =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["SearchTerm"] =
                "Término de búsqueda por número de orden o nombre del proveedor (máximo 100 caracteres). " +
                "Los caracteres %, _ y [ se buscan literalmente.",
            ["Status"] =
                "Estado exacto de la orden de compra: Draft, Sent, PartiallyReceived, Received o Cancelled.",
            ["SupplierId"] =
                "Proveedor exacto de la orden de compra.",
            ["WarehouseId"] =
                "Almacén destino exacto de la orden de compra.",
            ["CreatedFrom"] =
                "Límite inferior inclusivo del rango de creación: CreatedAtUtc >= createdFrom. " +
                "Instante UTC con offset explícito (por ejemplo, 2026-01-01T00:00:00Z).",
            ["CreatedTo"] =
                "Límite superior EXCLUSIVO del rango de creación: CreatedAtUtc < createdTo. " +
                "Instante UTC con offset explícito (por ejemplo, 2026-02-01T00:00:00Z). " +
                "Para un día local completo, envía el inicio del día siguiente. " +
                "Si createdFrom > createdTo devuelve 400 con code PurchaseOrder.InvalidDateRange.",
            ["PageNumber"] =
                "Página solicitada (>= 1). Fuera de rango devuelve 400 con code PurchaseOrder.PageNumberOutOfRange.",
            ["PageSize"] =
                "Tamaño de página entre 1 y 100. Fuera de rango devuelve 400 con code PurchaseOrder.PageSizeOutOfRange."
        };

    public Task TransformAsync(
        OpenApiOperation operation,
        OpenApiOperationTransformerContext context,
        CancellationToken cancellationToken)
    {
        if (!IsGetPurchaseOrders(context.Description) || operation.Parameters is null)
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

    private static bool IsGetPurchaseOrders(ApiDescription description)
    {
        return description.ActionDescriptor is ControllerActionDescriptor controllerAction
               && string.Equals(controllerAction.ControllerName, "PurchaseOrders", StringComparison.Ordinal)
               && string.Equals(controllerAction.ActionName, "GetPurchaseOrders", StringComparison.Ordinal)
               && string.Equals(description.HttpMethod, "GET", StringComparison.OrdinalIgnoreCase);
    }
}
