using System.Reflection;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Pos.Application.Common.Attributes;

namespace Pos.Architecture.Tests.Support;

public sealed record AuthorizationMatrixRow(
    string Controller,
    string Action,
    string HttpMethod,
    string Route,
    string UseCase,
    string Protection,
    string Permission,
    string Scope,
    string Anonymous);

/// <summary>
/// Genera la matriz reproducible endpoint × protección × permiso × ámbito a partir del código
/// real: controladores (sintaxis Roslyn) y casos de uso (reflexión sobre Pos.Application).
/// Nunca se mantiene a mano.
/// </summary>
public static class AuthorizationMatrixGenerator
{
    public const string MissingProtection = "MISSING";

    public static List<AuthorizationMatrixRow> BuildRows()
    {
        var applicationAssembly = typeof(Pos.Application.Common.Interfaces.IEventBus).Assembly;
        var useCaseTypes = applicationAssembly.GetTypes()
            .Where(type => type.IsClass)
            .Where(type => type.Name.EndsWith("Command", StringComparison.Ordinal) ||
                           type.Name.EndsWith("Query", StringComparison.Ordinal))
            .GroupBy(type => type.Name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);

        var index = SourceTreeIndex.ForDirectory(SolutionDirectory.PosApi);
        index.EnsureNoSyntaxErrors();

        var rows = new List<AuthorizationMatrixRow>();

        foreach (var file in index.Files)
        {
            foreach (var controller in file.Root.DescendantNodes().OfType<ClassDeclarationSyntax>())
            {
                if (!IsController(controller))
                {
                    continue;
                }

                string controllerRoute = GetStringAttributeArgument(controller.AttributeLists, "Route") ?? string.Empty;
                bool controllerAnonymous = HasAttribute(controller.AttributeLists, "AllowAnonymous");

                foreach (var method in controller.Members.OfType<MethodDeclarationSyntax>())
                {
                    var http = GetHttpVerb(method.AttributeLists);
                    if (http is null)
                    {
                        continue;
                    }

                    string route = NormalizeRoute(CombineRoute(controllerRoute, http.Value.Template));
                    bool allowAnonymous = controllerAnonymous || HasAttribute(method.AttributeLists, "AllowAnonymous");
                    var useCaseNames = FindDispatchedUseCaseNames(method);

                    if (useCaseNames.Count == 0)
                    {
                        rows.Add(new AuthorizationMatrixRow(
                            controller.Identifier.ValueText,
                            method.Identifier.ValueText,
                            http.Value.Verb,
                            route,
                            "—",
                            allowAnonymous ? "AllowAnonymous" : "AuthenticatedOnly",
                            "—",
                            "—",
                            allowAnonymous ? "sí" : "no"));
                        continue;
                    }

                    foreach (var useCaseName in useCaseNames)
                    {
                        var useCaseType = ResolveUseCase(useCaseName, useCaseTypes, file.FilePath, method.Identifier.ValueText);
                        rows.Add(BuildRow(controller.Identifier.ValueText, method.Identifier.ValueText, http.Value.Verb, route, allowAnonymous, useCaseType));
                    }
                }
            }
        }

        return rows
            .OrderBy(row => row.Controller, StringComparer.Ordinal)
            .ThenBy(row => row.Action, StringComparer.Ordinal)
            .ThenBy(row => row.HttpMethod, StringComparer.Ordinal)
            .ThenBy(row => row.UseCase, StringComparer.Ordinal)
            .ToList();
    }

    public static string Generate()
    {
        return GenerateTable(BuildRows());
    }

    /// <summary>
    /// Documento reproducible (resumen + tabla) que se incrusta en el ADR 0039 entre marcadores.
    /// </summary>
    public static string GenerateDocument()
    {
        var rows = BuildRows();
        int distinctUseCases = rows.Select(row => row.UseCase).Distinct(StringComparer.Ordinal).Count();

        var builder = new StringBuilder();
        builder.Append("**Resumen:** ")
            .Append(rows.Count).Append(" filas endpoint×caso de uso; ")
            .Append(distinctUseCases).Append(" casos de uso distintos; ")
            .Append(rows.Count(row => row.Protection == "HasPermission")).Append(" con `[HasPermission]`; ")
            .Append(rows.Count(row => row.Protection == "AuthenticatedOnly")).Append(" `[AuthenticatedOnly]`; ")
            .Append(rows.Count(row => row.Protection == "PublicUseCase")).Append(" `[PublicUseCase]`; ")
            .Append(rows.Count(row => row.Protection == "AllowAnonymous")).Append(" `[AllowAnonymous]`; ")
            .Append(rows.Count(row => row.Protection == MissingProtection)).Append(" sin protección.")
            .Append('\n');
        builder.Append('\n');
        builder.Append(GenerateTable(rows));

        return builder.ToString();
    }

    private static string GenerateTable(List<AuthorizationMatrixRow> rows)
    {
        var builder = new StringBuilder();

        builder.Append("| # | Endpoint | Controlador.Acción | Caso de uso | Protección | Permiso | Ámbito | Anónimo |").Append('\n');
        builder.Append("|---:|---|---|---|---|---|---|---|").Append('\n');

        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            builder.Append("| ").Append(i + 1)
                .Append(" | ").Append(Escape($"{row.HttpMethod} /{row.Route}"))
                .Append(" | ").Append(Escape($"{row.Controller}.{row.Action}"))
                .Append(" | ").Append(Escape(row.UseCase))
                .Append(" | ").Append(Escape(row.Protection))
                .Append(" | ").Append(Escape(row.Permission))
                .Append(" | ").Append(Escape(row.Scope))
                .Append(" | ").Append(Escape(row.Anonymous))
                .Append(" |").Append('\n');
        }

        return builder.ToString();
    }

    private static AuthorizationMatrixRow BuildRow(
        string controller,
        string action,
        string httpMethod,
        string route,
        bool allowAnonymous,
        Type useCaseType)
    {
        var permissions = useCaseType.GetCustomAttributes<HasPermissionAttribute>()
            .Select(attribute => attribute.Permission)
            .ToList();

        bool isPublic = useCaseType.GetCustomAttribute<PublicUseCaseAttribute>() is not null;
        bool isAuthenticatedOnly = useCaseType.GetCustomAttribute<AuthenticatedOnlyAttribute>() is not null;
        bool requiresTenant = useCaseType.GetCustomAttribute<RequiresTenantAttribute>() is not null;
        bool allowsNoTenant = useCaseType.GetCustomAttribute<AllowsNoTenantAttribute>() is not null;

        string protection;
        if (isPublic)
        {
            protection = "PublicUseCase";
        }
        else if (allowAnonymous)
        {
            protection = "AllowAnonymous";
        }
        else if (permissions.Count > 0)
        {
            protection = "HasPermission";
        }
        else if (isAuthenticatedOnly)
        {
            protection = "AuthenticatedOnly";
        }
        else
        {
            protection = MissingProtection;
        }

        string scope;
        if (requiresTenant)
        {
            scope = "Tenant";
        }
        else if (allowsNoTenant)
        {
            scope = "Sin tenant requerido";
        }
        else if (permissions.Count > 0)
        {
            scope = permissions.Any(permission => permission.StartsWith("Permissions.Platform.", StringComparison.Ordinal))
                ? "Plataforma"
                : "Tenant";
        }
        else
        {
            scope = "—";
        }

        return new AuthorizationMatrixRow(
            controller,
            action,
            httpMethod,
            route,
            useCaseType.Name,
            protection,
            permissions.Count > 0 ? string.Join(", ", permissions) : "—",
            scope,
            allowAnonymous ? "sí" : "no");
    }

    private static Type ResolveUseCase(
        string useCaseName,
        Dictionary<string, List<Type>> useCaseTypes,
        string filePath,
        string actionName)
    {
        if (!useCaseTypes.TryGetValue(useCaseName, out var matches))
        {
            throw new InvalidOperationException(
                $"No se encontró el caso de uso '{useCaseName}' despachado por {Path.GetFileName(filePath)}.{actionName} en Pos.Application.");
        }

        if (matches.Count != 1)
        {
            throw new InvalidOperationException(
                $"El caso de uso '{useCaseName}' despachado por {Path.GetFileName(filePath)}.{actionName} es ambiguo: " +
                string.Join(", ", matches.Select(type => type.FullName)));
        }

        return matches[0];
    }

    private static List<string> FindDispatchedUseCaseNames(MethodDeclarationSyntax method)
    {
        var names = new List<string>();
        foreach (var creation in method.DescendantNodes().OfType<ObjectCreationExpressionSyntax>())
        {
            string typeName = creation.Type.ToString();
            if (typeName.Contains('.'))
            {
                typeName = typeName[(typeName.LastIndexOf('.') + 1)..];
            }

            if ((typeName.EndsWith("Command", StringComparison.Ordinal) ||
                 typeName.EndsWith("Query", StringComparison.Ordinal)) &&
                !names.Contains(typeName, StringComparer.Ordinal))
            {
                names.Add(typeName);
            }
        }

        return names;
    }

    private static bool IsController(ClassDeclarationSyntax classDeclaration)
    {
        if (classDeclaration.Identifier.ValueText.EndsWith("Controller", StringComparison.Ordinal))
        {
            return true;
        }

        return classDeclaration.BaseList?.Types
            .Any(baseType => baseType.Type.ToString().EndsWith("ControllerBase", StringComparison.Ordinal)) == true;
    }

    private static bool HasAttribute(SyntaxList<AttributeListSyntax> attributeLists, string attributeName)
    {
        return attributeLists.SelectMany(list => list.Attributes)
            .Any(attribute => string.Equals(NormalizeAttributeName(attribute.Name.ToString()), attributeName, StringComparison.Ordinal));
    }

    private static string? GetStringAttributeArgument(SyntaxList<AttributeListSyntax> attributeLists, string attributeName)
    {
        foreach (var attribute in attributeLists.SelectMany(list => list.Attributes))
        {
            if (!string.Equals(NormalizeAttributeName(attribute.Name.ToString()), attributeName, StringComparison.Ordinal))
            {
                continue;
            }

            var argument = attribute.ArgumentList?.Arguments.FirstOrDefault();
            if (argument?.Expression is LiteralExpressionSyntax literal && literal.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.StringLiteralExpression))
            {
                return literal.Token.ValueText;
            }
        }

        return null;
    }

    private static (string Verb, string? Template)? GetHttpVerb(SyntaxList<AttributeListSyntax> attributeLists)
    {
        var verbs = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["HttpGet"] = "GET",
            ["HttpPost"] = "POST",
            ["HttpPut"] = "PUT",
            ["HttpPatch"] = "PATCH",
            ["HttpDelete"] = "DELETE",
            ["HttpHead"] = "HEAD",
            ["HttpOptions"] = "OPTIONS"
        };

        foreach (var attribute in attributeLists.SelectMany(list => list.Attributes))
        {
            string name = NormalizeAttributeName(attribute.Name.ToString());
            if (verbs.TryGetValue(name, out string? verb))
            {
                var argument = attribute.ArgumentList?.Arguments.FirstOrDefault();
                string? template = argument?.Expression is LiteralExpressionSyntax literal &&
                                   literal.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.StringLiteralExpression)
                    ? literal.Token.ValueText
                    : null;
                return (verb, template);
            }
        }

        return null;
    }

    private static string NormalizeAttributeName(string name)
    {
        string trimmed = name.Trim();
        if (trimmed.Contains('.'))
        {
            trimmed = trimmed[(trimmed.LastIndexOf('.') + 1)..];
        }

        if (trimmed.EndsWith("Attribute", StringComparison.Ordinal))
        {
            trimmed = trimmed[..^"Attribute".Length];
        }

        return trimmed;
    }

    private static string CombineRoute(string controllerRoute, string? template)
    {
        string route = controllerRoute.Trim('/');
        if (!string.IsNullOrWhiteSpace(template))
        {
            route = $"{route}/{template.Trim('/')}";
        }

        return route;
    }

    private static string NormalizeRoute(string route)
    {
        return route.Replace("{version:apiVersion}", "{version}", StringComparison.Ordinal);
    }

    private static string Escape(string value)
        => value.Replace("|", "\\|", StringComparison.Ordinal);
}
