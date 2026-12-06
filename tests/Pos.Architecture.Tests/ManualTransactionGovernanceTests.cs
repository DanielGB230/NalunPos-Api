using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Pos.Architecture.Tests.Support;
using Xunit;

namespace Pos.Architecture.Tests;

/// <summary>
/// Guarda de arquitectura: ninguna transacción manual en <c>src</c> puede iniciarse sin
/// envolverla en la estrategia de ejecución del proveedor. Con
/// <c>EnableRetryOnFailure</c>, EF Core lanza <c>InvalidOperationException</c> al abrir
/// una transacción de usuario fuera de <c>CreateExecutionStrategy()</c>.
/// </summary>
public class ManualTransactionGovernanceTests
{
    [Fact]
    public void SrcFiles_StartingManualTransactions_MustUseCreateExecutionStrategy()
    {
        SourceTreeIndex.EnsureNoSyntaxErrors(SourceTreeIndex.Src);
        var failures = new List<string>();

        foreach (var file in SourceTreeIndex.Src.Files)
        {
            foreach (var finding in ManualTransactionExecutionStrategyScanner.Scan(file.Root))
            {
                string relativePath = Path.GetRelativePath(SolutionDirectory.Root, file.FilePath);
                failures.Add($"- {relativePath}:{finding.LineNumber} | {finding.Invocation}");
            }
        }

        Assert.True(
            failures.Count == 0,
            "Toda transacción manual en src debe envolverse en Database.CreateExecutionStrategy():"
            + Environment.NewLine
            + string.Join(Environment.NewLine, failures));
    }

    [Theory]
    [InlineData("class C { void M(Microsoft.EntityFrameworkCore.DatabaseFacade db) { db.BeginTransaction(); } }")]
    [InlineData("class C { async System.Threading.Tasks.Task M(Microsoft.EntityFrameworkCore.DatabaseFacade db) { await db.BeginTransactionAsync(); } }")]
    [InlineData("class C { void M(System.Data.Common.DbConnection c) { c.BeginTransaction(); } }")]
    public void Scanner_WhenManualTransactionHasNoStrategy_DetectsViolation(string code)
    {
        var root = ParseSnippet(code);
        var findings = ManualTransactionExecutionStrategyScanner.Scan(root);

        Assert.Single(findings);
    }

    [Theory]
    [InlineData("class C { void M(Microsoft.EntityFrameworkCore.DatabaseFacade db) { db.CreateExecutionStrategy(); db.BeginTransaction(); } }")]
    [InlineData("class C { void M(Microsoft.Data.SqlClient.SqlConnection c) { c.BeginTransaction(); } }")]
    [InlineData("class C { void M() { var c = new Microsoft.Data.SqlClient.SqlConnection(); c.BeginTransaction(); } }")]
    [InlineData("class C { void M() { var value = 1; } }")]
    [InlineData("// db.BeginTransaction()\nclass C { string s = \"db.BeginTransaction()\"; }")]
    public void Scanner_IgnoresCodeWithStrategyOrWithoutManualTransactions(string code)
    {
        var root = ParseSnippet(code);
        var findings = ManualTransactionExecutionStrategyScanner.Scan(root);

        Assert.Empty(findings);
    }

    private static Microsoft.CodeAnalysis.CSharp.Syntax.CompilationUnitSyntax ParseSnippet(string code)
    {
        var tree = CSharpSyntaxTree.ParseText(code, new CSharpParseOptions(LanguageVersion.Latest));
        var errors = tree.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(
            errors.Count == 0,
            $"Snippet de prueba tiene errores de sintaxis:\n{string.Join("\n", errors.Select(e => e.GetMessage(System.Globalization.CultureInfo.InvariantCulture)))}");
        return tree.GetCompilationUnitRoot();
    }
}
