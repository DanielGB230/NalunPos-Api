using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.OpenApi;
using Pos.Application.Common.Attributes;

namespace Pos.Api.Extensions;

/// <summary>
/// Deriva centralmente las respuestas 401/403 del documento OpenAPI a partir de los mismos
/// metadatos de autorización que publica la matriz del ADR 0039: los atributos
/// <c>[HasPermission]</c>, <c>[AuthenticatedOnly]</c> y <c>[PublicUseCase]</c> de los comandos y
/// consultas que despacha cada acción.
/// </summary>
/// <remarks>
/// Regla de derivación:
/// <list type="bullet">
/// <item><c>[HasPermission]</c> → <c>401</c> y <c>403</c>.</item>
/// <item><c>[AuthenticatedOnly]</c> → <c>401</c>.</item>
/// <item><c>[PublicUseCase]</c> y <c>[AllowAnonymous]</c> → ninguna respuesta de autorización.</item>
/// </list>
/// Los flujos públicos de autenticación conservan además sus fallos de credenciales/estado
/// (<c>401</c> en login, refresh y logout; <c>403</c> en login y refresh) porque son respuestas
/// de negocio documentadas en los ADR 0024, 0030 y 0032 y ya probadas por HTTP; no son
/// respuestas de autorización de la matriz. Se declaran aquí de forma central para no degradar
/// el contrato al retirar los atributos manuales de las acciones.
/// </remarks>
internal sealed class AuthorizationResponsesOperationTransformer : IOpenApiOperationTransformer
{
    private static readonly string[] s_defaultContentTypes =
    [
        "application/json",
        "text/json",
        "text/plain"
    ];

    private static readonly Dictionary<short, OpCode> s_opCodes = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(field => field.FieldType == typeof(OpCode))
        .Select(field => (OpCode)field.GetValue(null)!)
        .ToDictionary(opCode => opCode.Value);

    private static readonly HashSet<string> s_publicAuthenticationUseCasesWithForbidden = new(StringComparer.Ordinal)
    {
        "LoginCommand",
        "RefreshTokenCommand"
    };

    private static readonly HashSet<string> s_publicAuthenticationUseCasesWithUnauthorized = new(StringComparer.Ordinal)
    {
        "LoginCommand",
        "RefreshTokenCommand",
        "LogoutCommand"
    };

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

        List<Type> useCases = ResolveDispatchedUseCases(controllerAction.MethodInfo);

        bool allowAnonymous = IsAllowAnonymous(controllerAction);

        bool isPublicUseCase = useCases.Any(type =>
            type.GetCustomAttribute<PublicUseCaseAttribute>(inherit: true) is not null);

        if (isPublicUseCase)
        {
            return (
                useCases.Any(type => s_publicAuthenticationUseCasesWithUnauthorized.Contains(type.Name)),
                useCases.Any(type => s_publicAuthenticationUseCasesWithForbidden.Contains(type.Name)));
        }

        if (allowAnonymous)
        {
            return (false, false);
        }

        bool hasPermission = useCases.Any(type =>
            type.GetCustomAttributes<HasPermissionAttribute>(inherit: true).Any());

        if (hasPermission)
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

    private static List<Type> ResolveDispatchedUseCases(MethodInfo method)
    {
        var useCases = new List<Type>();

        foreach (MethodInfo target in EnumerateScanTargets(method))
        {
            ScanMethod(target, useCases);
        }

        return useCases;
    }

    private static IEnumerable<MethodInfo> EnumerateScanTargets(MethodInfo method)
    {
        yield return method;

        // Las acciones async se compilan a una máquina de estados: el cuerpo original (donde
        // se construyen los comandos/consultas) vive en MoveNext, no en el método declarado.
        AsyncStateMachineAttribute? asyncStateMachine =
            method.GetCustomAttribute<AsyncStateMachineAttribute>();

        if (asyncStateMachine is not null)
        {
            MethodInfo? moveNext = asyncStateMachine.StateMachineType.GetMethod(
                "MoveNext",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

            if (moveNext is not null)
            {
                yield return moveNext;
            }
        }
    }

    private static void ScanMethod(MethodInfo method, List<Type> useCases)
    {
        MethodBody? body = method.GetMethodBody();
        byte[]? il = body?.GetILAsByteArray();
        if (il is null || il.Length == 0)
        {
            return;
        }

        int index = 0;

        while (index < il.Length)
        {
            short value = il[index++];
            if (value == 0xFE && index < il.Length)
            {
                value = (short)(0xFE00 | il[index++]);
            }

            if (!s_opCodes.TryGetValue(value, out OpCode opCode))
            {
                break;
            }

            if (opCode == OpCodes.Newobj)
            {
                int metadataToken = ReadInt32(il, index);
                Type? type = TryResolveCreatedType(method, metadataToken);
                if (type is not null && IsUseCase(type) && !useCases.Contains(type))
                {
                    useCases.Add(type);
                }
            }

            index += OperandSize(opCode.OperandType, il, index);
        }
    }

    private static Type? TryResolveCreatedType(MethodInfo method, int metadataToken)
    {
        try
        {
            MethodBase? constructor = method.Module.ResolveMethod(
                metadataToken,
                method.DeclaringType?.GetGenericArguments(),
                method.GetGenericArguments());

            return constructor?.DeclaringType;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static bool IsUseCase(Type type)
    {
        if (type.Namespace is null ||
            !type.Namespace.StartsWith("Pos.Application", StringComparison.Ordinal))
        {
            return false;
        }

        return type.Name.EndsWith("Command", StringComparison.Ordinal)
               || type.Name.EndsWith("Query", StringComparison.Ordinal);
    }

    private static int OperandSize(OperandType operandType, byte[] il, int index)
    {
        return operandType switch
        {
            OperandType.InlineNone => 0,
            OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
            OperandType.InlineVar => 2,
            OperandType.InlineBrTarget
                or OperandType.InlineField
                or OperandType.InlineI
                or OperandType.InlineMethod
                or OperandType.InlineSig
                or OperandType.InlineString
                or OperandType.InlineTok
                or OperandType.InlineType
                or OperandType.ShortInlineR => 4,
            OperandType.InlineI8 or OperandType.InlineR => 8,
            OperandType.InlineSwitch => 4 + (4 * ReadInt32(il, index)),
            _ => 0
        };
    }

    private static int ReadInt32(byte[] il, int index)
    {
        return BitConverter.ToInt32(il, index);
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
