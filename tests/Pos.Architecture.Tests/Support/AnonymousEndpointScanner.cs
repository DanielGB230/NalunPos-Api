using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Pos.Architecture.Tests.Support;

public sealed record AnonymousEndpointFinding(string Key, string Kind, int LineNumber);

/// <summary>
/// Detecta todo uso de anonimato en la capa HTTP: el atributo <c>[AllowAnonymous]</c>
/// (a nivel de clase o de acción) y la llamada fluida <c>.AllowAnonymous()</c> de minimal APIs.
/// </summary>
public static class AnonymousEndpointScanner
{
    private const string AllowAnonymousName = "AllowAnonymous";

    public static IReadOnlyList<AnonymousEndpointFinding> Scan(SyntaxNode root)
    {
        var findings = new List<AnonymousEndpointFinding>();

        foreach (var typeDecl in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
        {
            if (HasAllowAnonymousAttribute(typeDecl.AttributeLists))
            {
                findings.Add(new AnonymousEndpointFinding(
                    typeDecl.Identifier.ValueText,
                    "class-attribute",
                    GetLine(typeDecl)));
            }

            foreach (var method in typeDecl.Members.OfType<MethodDeclarationSyntax>())
            {
                if (HasAllowAnonymousAttribute(method.AttributeLists))
                {
                    findings.Add(new AnonymousEndpointFinding(
                        $"{typeDecl.Identifier.ValueText}.{method.Identifier.ValueText}",
                        "method-attribute",
                        GetLine(method)));
                }

                foreach (var invocation in method.DescendantNodes().OfType<InvocationExpressionSyntax>())
                {
                    if (IsFluentAllowAnonymous(invocation))
                    {
                        findings.Add(new AnonymousEndpointFinding(
                            $"{typeDecl.Identifier.ValueText}.{method.Identifier.ValueText}",
                            "fluent",
                            GetLine(invocation)));
                    }
                }
            }
        }

        return findings;
    }

    private static bool HasAllowAnonymousAttribute(SyntaxList<AttributeListSyntax> attributeLists)
    {
        foreach (var attribute in attributeLists.SelectMany(list => list.Attributes))
        {
            var name = NormalizeName(attribute.Name.ToString());
            if (string.Equals(name, AllowAnonymousName, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsFluentAllowAnonymous(InvocationExpressionSyntax invocation)
    {
        return invocation.Expression is MemberAccessExpressionSyntax memberAccess &&
               string.Equals(memberAccess.Name.Identifier.ValueText, AllowAnonymousName, StringComparison.Ordinal);
    }

    private static string NormalizeName(string name)
    {
        var trimmed = name.Trim();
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

    private static int GetLine(SyntaxNode node)
        => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
}
