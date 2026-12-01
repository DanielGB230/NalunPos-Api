using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Pos.Architecture.Tests.Support;

public sealed record SqlMessageAssertionFinding(int LineNumber, string Snippet);

/// <summary>
/// Detecta aserciones de xUnit que inspeccionan el texto del mensaje de una excepción
/// de base de datos. SQL Server localiza esos mensajes según el idioma de la sesión,
/// por lo que una aserción de texto puede fallar aunque el comportamiento sea correcto.
/// La regla exige comparar <c>SqlException.Number</c> a través de las utilidades de prueba.
/// </summary>
public static class SqlExceptionMessageAssertionScanner
{
    private static readonly HashSet<string> DatabaseExceptionTypes = new(StringComparer.Ordinal)
    {
        "DbException",
        "DbUpdateException",
        "DbUpdateConcurrencyException",
        "SqlException"
    };

    public static IReadOnlyList<SqlMessageAssertionFinding> Scan(CompilationUnitSyntax root)
    {
        ArgumentNullException.ThrowIfNull(root);

        var findings = new List<SqlMessageAssertionFinding>();

        foreach (var method in root.DescendantNodes().OfType<BaseMethodDeclarationSyntax>())
        {
            var databaseVariables = CollectDatabaseExceptionVariables(method);
            if (databaseVariables.Count == 0)
            {
                continue;
            }

            foreach (var invocation in method.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (!IsAssertInvocation(invocation))
                {
                    continue;
                }

                if (!invocation.ArgumentList.Arguments.Any(argument =>
                        UsesDatabaseExceptionMessage(argument.Expression, databaseVariables)))
                {
                    continue;
                }

                var line = invocation.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                findings.Add(new SqlMessageAssertionFinding(line, NormalizeSnippet(invocation)));
            }
        }

        return findings;
    }

    private static HashSet<string> CollectDatabaseExceptionVariables(BaseMethodDeclarationSyntax method)
    {
        var variables = new HashSet<string>(StringComparer.Ordinal);

        foreach (var node in method.DescendantNodes())
        {
            switch (node)
            {
                case CatchClauseSyntax catchClause when catchClause.Declaration is { } declaration
                    && IsDatabaseExceptionType(declaration.Type):
                    if (!string.IsNullOrEmpty(catchClause.Declaration.Identifier.ValueText))
                    {
                        variables.Add(catchClause.Declaration.Identifier.ValueText);
                    }

                    break;

                case VariableDeclaratorSyntax declarator when declarator.Parent is VariableDeclarationSyntax declaration:
                    if (IsDatabaseExceptionType(declaration.Type)
                        || (declarator.Initializer is { } initializer && ContainsDatabaseExceptionType(initializer.Value)))
                    {
                        variables.Add(declarator.Identifier.ValueText);
                    }

                    break;

                case ParameterSyntax parameter when IsDatabaseExceptionType(parameter.Type):
                    variables.Add(parameter.Identifier.ValueText);
                    break;

                case AssignmentExpressionSyntax assignment when assignment.Left is IdentifierNameSyntax target
                    && ContainsDatabaseExceptionType(assignment.Right):
                    variables.Add(target.Identifier.ValueText);
                    break;
            }
        }

        return variables;
    }

    private static bool IsDatabaseExceptionType(TypeSyntax? type)
    {
        var name = RightmostIdentifier(type);
        return name is not null && DatabaseExceptionTypes.Contains(name);
    }

    private static string? RightmostIdentifier(TypeSyntax? type)
        => type switch
        {
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
            QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
            AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
            NullableTypeSyntax nullable => RightmostIdentifier(nullable.ElementType),
            _ => null
        };

    private static bool ContainsDatabaseExceptionType(SyntaxNode node)
        => node.DescendantNodesAndSelf()
            .OfType<IdentifierNameSyntax>()
            .Any(identifier => DatabaseExceptionTypes.Contains(identifier.Identifier.ValueText));

    private static bool IsAssertInvocation(InvocationExpressionSyntax invocation)
        => invocation.Expression is MemberAccessExpressionSyntax member
            && ReceiverName(member.Expression) == "Assert";

    private static string? ReceiverName(ExpressionSyntax? expression)
        => expression switch
        {
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
            MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
            QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
            AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
            _ => null
        };

    private static bool UsesDatabaseExceptionMessage(ExpressionSyntax expression, HashSet<string> databaseVariables)
    {
        foreach (var node in expression.DescendantNodesAndSelf())
        {
            switch (node)
            {
                case MemberAccessExpressionSyntax member when member.Name.Identifier.ValueText == "Message":
                    if (RootsAtDatabaseVariable(member.Expression, databaseVariables))
                    {
                        return true;
                    }

                    break;

                case MemberBindingExpressionSyntax binding when binding.Name.Identifier.ValueText == "Message":
                    if (node.Parent is ConditionalAccessExpressionSyntax conditional
                        && RootsAtDatabaseVariable(conditional.Expression, databaseVariables))
                    {
                        return true;
                    }

                    break;
            }
        }

        return false;
    }

    private static bool RootsAtDatabaseVariable(ExpressionSyntax? expression, HashSet<string> databaseVariables)
    {
        var current = expression;

        while (current is not null)
        {
            switch (current)
            {
                case IdentifierNameSyntax identifier:
                    return databaseVariables.Contains(identifier.Identifier.ValueText);

                case MemberAccessExpressionSyntax member:
                    current = member.Expression;
                    break;

                case ConditionalAccessExpressionSyntax conditional:
                    current = conditional.Expression;
                    break;

                case ParenthesizedExpressionSyntax parenthesized:
                    current = parenthesized.Expression;
                    break;

                case PostfixUnaryExpressionSyntax postfix when postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression):
                    current = postfix.Operand;
                    break;

                case CastExpressionSyntax cast:
                    current = cast.Expression;
                    break;

                case AwaitExpressionSyntax awaited:
                    current = awaited.Expression;
                    break;

                case BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.CoalesceExpression):
                    current = binary.Left;
                    break;

                case ElementAccessExpressionSyntax elementAccess:
                    current = elementAccess.Expression;
                    break;

                case InvocationExpressionSyntax invocation:
                    return ContainsDatabaseExceptionType(invocation);

                default:
                    return false;
            }
        }

        return false;
    }

    private static string NormalizeSnippet(SyntaxNode node)
    {
        var singleLine = string.Join(
            " ",
            node.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        return singleLine.Length <= 220 ? singleLine : singleLine[..220] + "…";
    }
}
