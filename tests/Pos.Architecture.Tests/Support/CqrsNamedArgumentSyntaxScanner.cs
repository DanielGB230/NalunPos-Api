using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Pos.Architecture.Tests.Support;

public sealed record CqrsPositionalArgumentViolation(string FilePath, int LineNumber, string TypeName, string Expression);

/// <summary>
/// Analiza el AST de Roslyn para detectar instanciaciones posicionales de Commands/Queries CQRS.
/// </summary>
public static class CqrsNamedArgumentSyntaxScanner
{
    public static IReadOnlyList<CqrsPositionalArgumentViolation> FindPositionalConstructions(
        SyntaxNode root,
        IReadOnlySet<string> cqrsTypeNames,
        string filePath = "")
    {
        var violations = new List<CqrsPositionalArgumentViolation>();

        foreach (var creation in root.DescendantNodes().OfType<ObjectCreationExpressionSyntax>())
        {
            string typeName = GetSimpleTypeName(creation.Type);
            if (!cqrsTypeNames.Contains(typeName))
            {
                continue;
            }

            var arguments = creation.ArgumentList?.Arguments ?? default;
            if (arguments.Any(argument => argument.NameColon is null))
            {
                var line = creation.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                violations.Add(new CqrsPositionalArgumentViolation(
                    filePath,
                    line,
                    typeName,
                    creation.ToString()));
            }
        }

        return violations;
    }

    public static int CountCqrsConstructions(SyntaxNode root, IReadOnlySet<string> cqrsTypeNames)
    {
        return root.DescendantNodes()
            .OfType<ObjectCreationExpressionSyntax>()
            .Count(creation => cqrsTypeNames.Contains(GetSimpleTypeName(creation.Type)));
    }

    private static string GetSimpleTypeName(TypeSyntax type)
    {
        return type switch
        {
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
            GenericNameSyntax genericName => genericName.Identifier.ValueText,
            QualifiedNameSyntax qualifiedName => GetSimpleTypeName(qualifiedName.Right),
            AliasQualifiedNameSyntax aliasQualifiedName => GetSimpleTypeName(aliasQualifiedName.Name),
            _ => type.ToString()
        };
    }
}
