using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Pos.Architecture.Tests.Support;

public sealed record ManualTransactionFinding(int LineNumber, string Invocation);

/// <summary>
/// Detecta transacciones manuales (<c>BeginTransaction</c> / <c>BeginTransactionAsync</c>)
/// en archivos que no invocan <c>CreateExecutionStrategy</c>. EF Core rechaza las
/// transacciones iniciadas por el usuario cuando el proveedor configura reintentos.
/// </summary>
/// <remarks>
/// La regla protege las transacciones que EF Core gestiona o vigila: las de
/// <c>DatabaseFacade</c>, las de un <c>DbConnection</c> y las de la conexión subyacente
/// obtenida con <c>GetDbConnection()</c>. Una <c>SqlConnection</c> creada explícitamente por
/// el código (por ejemplo, la conexión dedicada del guard de concurrencia por tenant) no está
/// gobernada por la estrategia de reintentos de EF: su transacción es propia y se libera al
/// confirmar, revertir o romperse la conexión. Esa excepción es deliberada y acotada al tipo
/// <c>SqlConnection</c>; cualquier otro receptor sigue siendo una violación.
/// </remarks>
public static class ManualTransactionExecutionStrategyScanner
{
    private static readonly string[] ManualTransactionMethods =
    [
        "BeginTransaction",
        "BeginTransactionAsync"
    ];

    private const string ExecutionStrategyMethod = "CreateExecutionStrategy";

    public static IReadOnlyList<ManualTransactionFinding> Scan(CompilationUnitSyntax root)
    {
        ArgumentNullException.ThrowIfNull(root);

        var invocations = root.DescendantNodes().OfType<InvocationExpressionSyntax>().ToList();

        if (invocations.Any(invocation => IsCallTo(invocation, ExecutionStrategyMethod)))
        {
            return Array.Empty<ManualTransactionFinding>();
        }

        return invocations
            .Where(invocation => ManualTransactionMethods.Any(name => IsCallTo(invocation, name)))
            .Where(invocation => !IsDedicatedSqlConnectionTransaction(invocation, root))
            .Select(invocation => new ManualTransactionFinding(
                invocation.GetLocation().GetLineSpan().StartLinePosition.Line + 1,
                invocation.ToString()))
            .ToList();
    }

    private static bool IsDedicatedSqlConnectionTransaction(
        InvocationExpressionSyntax invocation,
        CompilationUnitSyntax root)
    {
        if (invocation.Expression is not MemberAccessExpressionSyntax memberAccess)
        {
            return false;
        }

        return string.Equals(
            ResolveReceiverType(memberAccess.Expression, root),
            "SqlConnection",
            StringComparison.Ordinal);
    }

    private static string? ResolveReceiverType(ExpressionSyntax expression, CompilationUnitSyntax root)
    {
        switch (expression)
        {
            case IdentifierNameSyntax identifier:
                return ResolveIdentifierType(identifier, root);

            case MemberAccessExpressionSyntax memberAccess
                when string.Equals(memberAccess.Name.Identifier.ValueText, "Database", StringComparison.Ordinal):
                return "DatabaseFacade";

            case InvocationExpressionSyntax invocation
                when invocation.Expression is MemberAccessExpressionSyntax call &&
                     string.Equals(call.Name.Identifier.ValueText, "GetDbConnection", StringComparison.Ordinal):
                return "DbConnection";

            default:
                return null;
        }
    }

    private static string? ResolveIdentifierType(IdentifierNameSyntax identifier, CompilationUnitSyntax root)
    {
        string name = identifier.Identifier.ValueText;
        int position = identifier.SpanStart;

        VariableDeclaratorSyntax? variable = root.DescendantNodes()
            .OfType<VariableDeclaratorSyntax>()
            .Where(candidate => string.Equals(candidate.Identifier.ValueText, name, StringComparison.Ordinal))
            .Where(candidate => candidate.SpanStart < position)
            .OrderByDescending(candidate => candidate.SpanStart)
            .FirstOrDefault();

        if (variable?.Parent is VariableDeclarationSyntax declaration)
        {
            return ResolveTypeName(declaration.Type, variable);
        }

        ParameterSyntax? parameter = root.DescendantNodes()
            .OfType<ParameterSyntax>()
            .Where(candidate => string.Equals(candidate.Identifier.ValueText, name, StringComparison.Ordinal))
            .Where(candidate => candidate.SpanStart < position)
            .OrderByDescending(candidate => candidate.SpanStart)
            .FirstOrDefault();

        if (parameter?.Type is not null)
        {
            return LastName(parameter.Type);
        }

        FieldDeclarationSyntax? field = root.DescendantNodes()
            .OfType<FieldDeclarationSyntax>()
            .Where(candidate => candidate.Declaration.Variables.Any(variable =>
                string.Equals(variable.Identifier.ValueText, name, StringComparison.Ordinal)))
            .FirstOrDefault();

        if (field is not null)
        {
            return LastName(field.Declaration.Type);
        }

        PropertyDeclarationSyntax? property = root.DescendantNodes()
            .OfType<PropertyDeclarationSyntax>()
            .Where(candidate => string.Equals(candidate.Identifier.ValueText, name, StringComparison.Ordinal))
            .FirstOrDefault();

        return property is null ? null : LastName(property.Type);
    }

    private static string? ResolveTypeName(TypeSyntax type, VariableDeclaratorSyntax declarator)
    {
        if (type is IdentifierNameSyntax identifier &&
            string.Equals(identifier.Identifier.ValueText, "var", StringComparison.Ordinal))
        {
            return declarator.Initializer?.Value is ObjectCreationExpressionSyntax creation
                ? LastName(creation.Type)
                : null;
        }

        return LastName(type);
    }

    private static string LastName(TypeSyntax type)
    {
        return type switch
        {
            QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
            AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
            GenericNameSyntax generic => generic.Identifier.ValueText,
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
            NullableTypeSyntax nullable => LastName(nullable.ElementType),
            _ => type.ToString()
        };
    }

    private static bool IsCallTo(InvocationExpressionSyntax invocation, string methodName)
    {
        string? invokedName = invocation.Expression switch
        {
            MemberAccessExpressionSyntax memberAccess => memberAccess.Name.Identifier.ValueText,
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
            _ => null
        };

        return string.Equals(invokedName, methodName, StringComparison.Ordinal);
    }
}
