using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Pos.Architecture.Tests.Support;

public sealed record CqrsTupleReturnViolation(string FilePath, int LineNumber, string TypeName, string BaseType);

/// <summary>
/// Analiza el AST de Roslyn para detectar declaraciones CQRS (<c>IQuery&lt;T&gt;</c> o
/// <c>ICommand&lt;T&gt;</c>) cuyo tipo de respuesta es o contiene una tupla.
/// </summary>
public static class CqrsTupleReturnSyntaxScanner
{
    public static IReadOnlyList<CqrsTupleReturnViolation> FindTupleResponses(
        SyntaxNode root,
        string filePath = "")
    {
        var violations = new List<CqrsTupleReturnViolation>();

        foreach (TypeDeclarationSyntax declaration in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
        {
            if (declaration.BaseList is null)
            {
                continue;
            }

            foreach (BaseTypeSyntax baseType in declaration.BaseList.Types)
            {
                if (baseType.Type is not GenericNameSyntax genericName)
                {
                    continue;
                }

                string interfaceName = genericName.Identifier.ValueText;
                if (!string.Equals(interfaceName, "IQuery", StringComparison.Ordinal) &&
                    !string.Equals(interfaceName, "ICommand", StringComparison.Ordinal))
                {
                    continue;
                }

                if (!ContainsTupleSyntax(genericName.TypeArgumentList))
                {
                    continue;
                }

                int line = declaration.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                violations.Add(new CqrsTupleReturnViolation(
                    filePath,
                    line,
                    declaration.Identifier.ValueText,
                    baseType.Type.ToString()));
            }
        }

        return violations;
    }

    private static bool ContainsTupleSyntax(TypeArgumentListSyntax typeArgumentList)
    {
        foreach (SyntaxNode node in typeArgumentList.DescendantNodesAndSelf())
        {
            if (node is TupleTypeSyntax)
            {
                return true;
            }

            if (node is SimpleNameSyntax simpleName &&
                (string.Equals(simpleName.Identifier.ValueText, "Tuple", StringComparison.Ordinal) ||
                 string.Equals(simpleName.Identifier.ValueText, "ValueTuple", StringComparison.Ordinal)))
            {
                return true;
            }
        }

        return false;
    }
}
