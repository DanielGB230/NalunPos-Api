using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Pos.Architecture.Tests.Support;
using Xunit;

namespace Pos.Architecture.Tests;

public class SqlErrorAssertionGovernanceTests
{
    private static readonly string IntegrationTestsDirectory =
        Path.Combine(SolutionDirectory.Root, "tests", "Pos.IntegrationTests");

    private static readonly string AllowedMessageInspectionFile =
        Path.Combine(IntegrationTestsDirectory, "Support", "SqlExceptionAssert.cs");

    private static CompilationUnitSyntax ParseSnippet(string code)
    {
        var tree = CSharpSyntaxTree.ParseText(code, new CSharpParseOptions(LanguageVersion.Latest));
        var errors = tree.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(
            errors.Count == 0,
            $"Snippet de prueba tiene errores de sintaxis:\n{string.Join("\n", errors.Select(e => e.GetMessage(System.Globalization.CultureInfo.InvariantCulture)))}");
        return tree.GetCompilationUnitRoot();
    }

    [Fact]
    public void IntegrationTests_MustNot_AssertOnDatabaseExceptionMessageText()
    {
        var index = SourceTreeIndex.ForDirectory(IntegrationTestsDirectory);
        index.EnsureNoSyntaxErrors();

        var failures = new List<string>();
        foreach (var file in index.Files)
        {
            if (string.Equals(
                    Path.GetFullPath(file.FilePath),
                    Path.GetFullPath(AllowedMessageInspectionFile),
                    StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (var finding in SqlExceptionMessageAssertionScanner.Scan(file.Root))
            {
                var relativePath = Path.GetRelativePath(SolutionDirectory.Root, file.FilePath);
                failures.Add($"- {relativePath}:{finding.LineNumber} | {finding.Snippet}");
            }
        }

        Assert.True(
            failures.Count == 0,
            "Las pruebas de Integración no pueden basar aserciones en el texto del mensaje de una excepción de base de datos " +
            "(SQL Server lo localiza según el idioma). Usa SqlExceptionAssert con SqlException.Number:\n" +
            string.Join("\n", failures));
    }

    [Theory]
    [InlineData("class C { async System.Threading.Tasks.Task M() { var ex = await Xunit.Assert.ThrowsAsync<Microsoft.EntityFrameworkCore.DbUpdateException>(() => System.Threading.Tasks.Task.CompletedTask); Xunit.Assert.Contains(\"block predicate\", ex.Message); } }")]
    [InlineData("class C { void M() { try { } catch (Microsoft.Data.SqlClient.SqlException ex) { Xunit.Assert.Contains(\"FOREIGN KEY\", ex.Message); } } }")]
    [InlineData("class C { void M(System.Data.Common.DbException ex) { Xunit.Assert.Contains(\"CHECK\", ex.Message); } }")]
    [InlineData("class C { void M(Microsoft.EntityFrameworkCore.DbUpdateException ex) { Xunit.Assert.Contains(\"x\", ex.InnerException?.Message ?? ex.Message); } }")]
    [InlineData("class C { void M(Microsoft.Data.SqlClient.SqlException ex) { Xunit.Assert.True(ex.Message.Contains(\"x\")); } }")]
    [InlineData("class C { void M(Microsoft.EntityFrameworkCore.DbUpdateException ex) { var sql = ex.InnerException as Microsoft.Data.SqlClient.SqlException; Xunit.Assert.Contains(\"x\", sql!.Message); } }")]
    public void SqlExceptionMessageAssertionScanner_WhenAssertReadsDatabaseMessage_DetectsViolation(string code)
    {
        var root = ParseSnippet(code);

        var findings = SqlExceptionMessageAssertionScanner.Scan(root);

        Assert.Single(findings);
    }

    [Theory]
    [InlineData("class C { void M() { var ex = Xunit.Assert.Throws<System.InvalidOperationException>(() => { }); Xunit.Assert.Contains(\"debe terminar en 'Tests'\", ex.Message); } }")]
    [InlineData("class C { void M(Microsoft.Data.SqlClient.SqlException ex) { Xunit.Assert.Equal(33504, ex.Number); } }")]
    [InlineData("class C { void M(string message) { Xunit.Assert.Contains(\"x\", message); } }")]
    [InlineData("class C { void M(Response response) { Xunit.Assert.Equal(\"x\", response.Message); } }")]
    [InlineData("class C { string s = \"Assert.Contains(\\\"block predicate\\\", ex.Message)\"; }")]
    public void SqlExceptionMessageAssertionScanner_IgnoresNonDatabaseMessages(string code)
    {
        var root = ParseSnippet(code);

        var findings = SqlExceptionMessageAssertionScanner.Scan(root);

        Assert.Empty(findings);
    }
}
