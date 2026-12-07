using System.Reflection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.OpenApi;
using Pos.Application.Common.Attributes;

namespace Pos.Api.Extensions;

/// <summary>
/// Deriva las respuestas 401/403 del documento OpenAPI desde los casos de uso declarados
/// explícitamente por cada acción mediante <c>[UseCase&lt;T&gt;]</c>.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><c>[HasPermission]</c> → <c>401</c> y <c>403</c>.</item>
/// <item><c>[AuthenticatedOnly]</c> → <c>401</c>.</item>
/// <item><c>[PublicUseCase]</c> → las respuestas declaradas en sus propiedades de metadato.</item>
/// <item><c>[AllowAnonymous]</c> → ninguna respuesta de autorización.</item>
/// </list>
/// </remarks>
internal sealed class AuthorizationResponsesOperationTransformer : IOpenApiOperationTransformer
{
    private static readonly string[] s_defaultContentTypes =
    [
        "application/json",
        "text/json",
        "text/plain"
    ];

    public Task TransformAsync(
        OpenApiOperation operation,
        OpenApiOperationTransformerContext context,
        CancellationToken cancellationToken)
    {
        (bool unauthorized, bool forbidden) = ResolveResponses(context.Description);

        operation.Responses ??= new OpenApiResponses();
        List<string> contentTypes = ResolveContentTypes(context.Description);

        if (unauthorized)
        {
            operation.Responses["401"] = CreateProblemDetailsResponse(context, 401, contentTypes);
        }

        if (forbidden)
        {
            operation.Responses["403"] = CreateProblemDetailsResponse(context, 403, contentTypes);
        }

        return Task.CompletedTask;
    }

    private static (bool Unauthorized, bool Forbidden) ResolveResponses(ApiDescription description)
    {
        if (description.ActionDescriptor is not ControllerActionDescriptor controllerAction)
        {
            return (false, false);
        }

        Type[] useCases = controllerAction.MethodInfo
            .GetCustomAttributes<UseCaseAttribute>(inherit: true)
            .Select(attribute => attribute.UseCaseType)
            .ToArray();

        PublicUseCaseAttribute[] publicUseCases = useCases
            .Select(type => type.GetCustomAttribute<PublicUseCaseAttribute>(inherit: true))
            .Where(attribute => attribute is not null)
            .Select(attribute => attribute!)
            .ToArray();

        if (publicUseCases.Length > 0)
        {
            return (
                publicUseCases.Any(attribute => attribute.ReturnsUnauthorized),
                publicUseCases.Any(attribute => attribute.ReturnsForbidden));
        }

        if (IsAllowAnonymous(controllerAction))
        {
            return (false, false);
        }

        if (useCases.Any(type => type.GetCustomAttributes<HasPermissionAttribute>(inherit: true).Any()))
        {
            return (true, true);
        }

        bool authenticatedOnly = useCases.Any(type =>
            type.GetCustomAttribute<AuthenticatedOnlyAttribute>(inherit: true) is not null);

        return authenticatedOnly ? (true, false) : (false, false);
    }

    private static bool IsAllowAnonymous(ControllerActionDescriptor controllerAction)
    {
        return controllerAction.MethodInfo
                   .GetCustomAttributes<Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute>(inherit: true)
                   .Any()
               || controllerAction.ControllerTypeInfo
                   .GetCustomAttributes<Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute>(inherit: true)
                   .Any();
    }

    private static List<string> ResolveContentTypes(ApiDescription description)
    {
        if (description.ActionDescriptor is ControllerActionDescriptor controllerAction)
        {
            ProducesAttribute? produces =
                controllerAction.MethodInfo.GetCustomAttribute<ProducesAttribute>(inherit: true)
                ?? controllerAction.ControllerTypeInfo.GetCustomAttribute<ProducesAttribute>(inherit: true);

            if (produces is not null && produces.ContentTypes.Count > 0)
            {
                return [.. produces.ContentTypes];
            }
        }

        HashSet<string> declared = description.SupportedResponseTypes
            .SelectMany(responseType => responseType.ApiResponseFormats)
            .Select(format => format.MediaType)
            .Where(mediaType => !string.IsNullOrEmpty(mediaType))
            .ToHashSet(StringComparer.Ordinal);

        if (declared.Count == 0)
        {
            return [.. s_defaultContentTypes];
        }

        return s_defaultContentTypes
            .Where(declared.Contains)
            .Concat(declared.Except(s_defaultContentTypes, StringComparer.Ordinal))
            .ToList();
    }

    private static OpenApiResponse CreateProblemDetailsResponse(
        OpenApiOperationTransformerContext context,
        int statusCode,
        List<string> contentTypes)
    {
        var content = new Dictionary<string, OpenApiMediaType>(StringComparer.Ordinal);

        foreach (string contentType in contentTypes)
        {
            content[contentType] = CreateMediaType(context);
        }

        return new OpenApiResponse
        {
            Description = ReasonPhrases.GetReasonPhrase(statusCode),
            Content = content
        };
    }

    private static OpenApiMediaType CreateMediaType(OpenApiOperationTransformerContext context)
    {
        return new OpenApiMediaType
        {
            Schema = new OpenApiSchemaReference("ProblemDetails", context.Document, null)
        };
    }
}
