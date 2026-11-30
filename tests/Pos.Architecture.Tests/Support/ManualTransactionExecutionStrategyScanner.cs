using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Pos.Architecture.Tests.Support;

public sealed record ManualTransactionFinding(int LineNumber, string Invocation);

/// <summary>
/// Detecta transacciones manuales (<c>BeginTransaction</c> / <c>BeginTransactionAsync</c>)
/// en archivos que no invocan <c>CreateExecutionStrategy</c>. EF Core rechaza las
/// transacciones iniciadas por el usuario cuando el proveedor configura reintentos.
/// </summary>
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
            .Select(invocation => new ManualTransactionFinding(
                invocation.GetLocation().GetLineSpan().StartLinePosition.Line + 1,
                invocation.ToString()))
            .ToList();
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
