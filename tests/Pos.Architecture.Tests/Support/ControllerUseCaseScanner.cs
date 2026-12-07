using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Pos.Architecture.Tests.Support;

public sealed record ControllerUseCaseAction(
    string FilePath,
    string Controller,
    string Action,
    IReadOnlyList<string> DeclaredUseCases,
    IReadOnlyList<string> ConstructedUseCases,
    IReadOnlyList<string> DispatchedUseCases);

/// <summary>
/// Cruza, con Roslyn, los casos de uso declarados mediante [UseCase&lt;T&gt;] con los que cada
/// acción construye y entrega a IDispatcher. La matriz consume la misma fuente declarativa.
/// </summary>
public static class ControllerUseCaseScanner
{
    public static IReadOnlyList<ControllerUseCaseAction> Scan(SourceTreeIndex index)
    {
        index.EnsureNoSyntaxErrors();

        return index.Files
            .SelectMany(file => file.Root.DescendantNodes().OfType<ClassDeclarationSyntax>()
                .Where(IsController)
                .SelectMany(controller => controller.Members.OfType<MethodDeclarationSyntax>()
                    .Select(method => AnalyzeMethod(file.FilePath, controller, method))))
            .ToList();
    }

    public static IReadOnlyList<ControllerUseCaseAction> ScanSource(string source, string filePath)
    {
        CompilationUnitSyntax root = CSharpSyntaxTree.ParseText(source).GetCompilationUnitRoot();

        return root.DescendantNodes().OfType<ClassDeclarationSyntax>()
            .Where(IsController)
            .SelectMany(controller => controller.Members.OfType<MethodDeclarationSyntax>()
                .Select(method => AnalyzeMethod(filePath, controller, method)))
            .ToList();
    }

    public static IReadOnlyList<string> FindMismatches(IEnumerable<ControllerUseCaseAction> actions)
    {
        var failures = new List<string>();

        foreach (ControllerUseCaseAction action in actions)
        {
            string location = $"{Path.GetFileName(action.FilePath)}.{action.Controller}.{action.Action}";

            if (action.DispatchedUseCases.Count > 0 && action.DeclaredUseCases.Count == 0)
            {
                failures.Add($"{location}: despacha {Format(action.DispatchedUseCases)} sin declarar [UseCase<T>].");
            }

            if (action.DeclaredUseCases.Distinct(StringComparer.Ordinal).Count() != action.DeclaredUseCases.Count)
            {
                failures.Add($"{location}: declara atributos [UseCase<T>] duplicados ({Format(action.DeclaredUseCases)}).");
            }

            if (!SameSet(action.DeclaredUseCases, action.ConstructedUseCases))
            {
                failures.Add(
                    $"{location}: [UseCase<T>] declara {Format(action.DeclaredUseCases)}, pero el cuerpo construye {Format(action.ConstructedUseCases)}.");
            }

            if (!SameSet(action.ConstructedUseCases, action.DispatchedUseCases))
            {
                failures.Add(
                    $"{location}: el cuerpo construye {Format(action.ConstructedUseCases)}, pero IDispatcher despacha {Format(action.DispatchedUseCases)}.");
            }
        }

        return failures;
    }

    public static ControllerUseCaseAction AnalyzeMethod(
        string filePath,
        ClassDeclarationSyntax controller,
        MethodDeclarationSyntax method)
    {
        string[] declared = method.AttributeLists.SelectMany(list => list.Attributes)
            .Select(GetDeclaredUseCase)
            .Where(name => name is not null)
            .Select(name => name!)
            .ToArray();

        Dictionary<string, string[]> constructedByVariable = method.DescendantNodes()
            .OfType<VariableDeclaratorSyntax>()
            .Select(variable => (variable.Identifier.ValueText, Creation: GetUseCaseCreation(variable.Initializer?.Value)))
            .Where(entry => entry.Creation is not null)
            .GroupBy(entry => entry.ValueText, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group.Select(entry => NormalizeTypeName(entry.Creation!.Type)).ToArray(),
                StringComparer.Ordinal);

        string[] constructed = method.DescendantNodes().OfType<ObjectCreationExpressionSyntax>()
            .Select(creation => GetUseCaseName(creation.Type))
            .Where(name => name is not null)
            .Select(name => name!)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        string[] dispatched = method.DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Where(IsDispatcherInvocation)
            .Select(invocation => invocation.ArgumentList.Arguments.FirstOrDefault()?.Expression)
            .SelectMany(expression => ResolveDispatchedUseCases(expression, constructedByVariable))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        return new ControllerUseCaseAction(
            filePath,
            controller.Identifier.ValueText,
            method.Identifier.ValueText,
            declared,
            constructed,
            dispatched);
    }

    private static string? GetDeclaredUseCase(AttributeSyntax attribute)
    {
        GenericNameSyntax? genericName = attribute.Name switch
        {
            GenericNameSyntax generic => generic,
            QualifiedNameSyntax qualified => qualified.Right as GenericNameSyntax,
            _ => null
        };

        if (genericName is null || NormalizeAttributeName(genericName.Identifier.ValueText) != "UseCase" ||
            genericName.TypeArgumentList.Arguments.Count != 1)
        {
            return null;
        }

        return NormalizeTypeName(genericName.TypeArgumentList.Arguments[0]);
    }

    private static bool IsDispatcherInvocation(InvocationExpressionSyntax invocation)
    {
        string methodName = invocation.Expression switch
        {
            MemberAccessExpressionSyntax memberAccess => memberAccess.Name.Identifier.ValueText,
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
            _ => string.Empty
        };

        return methodName is "SendAsync" or "QueryAsync";
    }

    private static string[] ResolveDispatchedUseCases(
        ExpressionSyntax? expression,
        Dictionary<string, string[]> constructedByVariable)
    {
        ObjectCreationExpressionSyntax? creation = GetUseCaseCreation(expression);
        if (creation is not null)
        {
            return [GetUseCaseName(creation.Type)!];
        }

        return expression is IdentifierNameSyntax identifier &&
               constructedByVariable.TryGetValue(identifier.Identifier.ValueText, out string[]? useCases)
            ? useCases
            : [];
    }

    private static ObjectCreationExpressionSyntax? GetUseCaseCreation(ExpressionSyntax? expression)
    {
        return expression switch
        {
            ObjectCreationExpressionSyntax creation when GetUseCaseName(creation.Type) is not null => creation,
            ParenthesizedExpressionSyntax parenthesized => GetUseCaseCreation(parenthesized.Expression),
            _ => null
        };
    }

    private static string? GetUseCaseName(TypeSyntax type)
    {
        string name = NormalizeTypeName(type);
        return name.EndsWith("Command", StringComparison.Ordinal) ||
               name.EndsWith("Query", StringComparison.Ordinal)
            ? name
            : null;
    }

    private static string NormalizeTypeName(TypeSyntax type)
    {
        string name = type.ToString().Replace("global::", string.Empty, StringComparison.Ordinal);
        int lastSeparator = name.LastIndexOf('.');
        return lastSeparator >= 0 ? name[(lastSeparator + 1)..] : name;
    }

    private static string NormalizeAttributeName(string name)
    {
        return name.EndsWith("Attribute", StringComparison.Ordinal) ? name[..^"Attribute".Length] : name;
    }

    private static bool SameSet(IReadOnlyList<string> left, IReadOnlyList<string> right)
    {
        return left.Count == right.Count &&
               left.Distinct(StringComparer.Ordinal).Count() == left.Count &&
               right.Distinct(StringComparer.Ordinal).Count() == right.Count &&
               left.ToHashSet(StringComparer.Ordinal).SetEquals(right);
    }

    private static string Format(IEnumerable<string> useCases)
    {
        string[] values = useCases.ToArray();
        return values.Length == 0 ? "ninguno" : string.Join(", ", values);
    }

    private static bool IsController(ClassDeclarationSyntax declaration)
    {
        return declaration.Identifier.ValueText.EndsWith("Controller", StringComparison.Ordinal) ||
               declaration.BaseList?.Types.Any(baseType =>
                   baseType.Type.ToString().EndsWith("ControllerBase", StringComparison.Ordinal)) == true;
    }
}
