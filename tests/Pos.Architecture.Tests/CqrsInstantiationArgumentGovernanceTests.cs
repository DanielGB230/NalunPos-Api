using Microsoft.CodeAnalysis.CSharp;
using Pos.Architecture.Tests.Support;
using Xunit;

namespace Pos.Architecture.Tests;

/// <summary>
/// F1.P.2-API: todo Command/Query CQRS instanciado en Pos.Api debe usar argumentos nombrados.
/// El análisis sintáctico sobre el AST de Roslyn impide que un mapeo posicional vuelva a
/// desalinearse en silencio cuando cambie el orden de los parámetros del record.
/// </summary>
public class CqrsInstantiationArgumentGovernanceTests
{
    [Fact]
    public void Every_Cqrs_Command_Or_Query_Constructed_In_PosApi_Must_Use_Named_Arguments()
    {
        var cqrsTypeNames = CqrsTypeCatalog.GetCommands()
            .Concat(CqrsTypeCatalog.GetQueries())
            .Select(type => type.Name)
            .ToHashSet(StringComparer.Ordinal);

        Assert.NotEmpty(cqrsTypeNames);

        // Autoverificación del escáner con fuente simulada: debe detectar la construcción
        // posicional y aceptar la construcción con argumentos nombrados.
        const string simulatedPositionalSource = """
            public sealed class SimulatedController
            {
                public object Build(object request) =>
                    new CreateSupplierCommand(request.Name, request.TaxId);
            }
            """;
        const string simulatedNamedSource = """
            public sealed class SimulatedController
            {
                public object Build(object request) =>
                    new CreateSupplierCommand(Name: request.Name, TaxId: request.TaxId);
            }
            """;

        var simulatedPositionalTree = CSharpSyntaxTree.ParseText(
            simulatedPositionalSource,
            new CSharpParseOptions(LanguageVersion.Latest));
        var simulatedNamedTree = CSharpSyntaxTree.ParseText(
            simulatedNamedSource,
            new CSharpParseOptions(LanguageVersion.Latest));

        var simulatedViolations = CqrsNamedArgumentSyntaxScanner.FindPositionalConstructions(
            simulatedPositionalTree.GetRoot(),
            cqrsTypeNames,
            "SimulatedController.cs");
        var simulatedNamedViolations = CqrsNamedArgumentSyntaxScanner.FindPositionalConstructions(
            simulatedNamedTree.GetRoot(),
            cqrsTypeNames,
            "SimulatedController.cs");

        Assert.Contains(
            simulatedViolations,
            violation => violation.TypeName == "CreateSupplierCommand" &&
                         violation.LineNumber == 4 &&
                         violation.Expression.Contains("CreateSupplierCommand", StringComparison.Ordinal));
        Assert.Empty(simulatedNamedViolations);

        var apiIndex = SourceTreeIndex.ForDirectory(SolutionDirectory.PosApi);
        apiIndex.EnsureNoSyntaxErrors();

        var violations = new List<string>();
        var inspectedConstructions = 0;

        foreach (var file in apiIndex.Files)
        {
            inspectedConstructions += CqrsNamedArgumentSyntaxScanner.CountCqrsConstructions(
                file.Root,
                cqrsTypeNames);

            var fileViolations = CqrsNamedArgumentSyntaxScanner.FindPositionalConstructions(
                file.Root,
                cqrsTypeNames,
                file.FilePath);

            foreach (var violation in fileViolations)
            {
                var relativePath = Path.GetRelativePath(SolutionDirectory.Root, violation.FilePath);
                violations.Add(
                    $"{relativePath}:{violation.LineNumber}: '{violation.TypeName}' se construye con argumentos posicionales: {violation.Expression}");
            }
        }

        Assert.True(
            inspectedConstructions > 0,
            "El escáner no encontró ninguna construcción de Command/Query en Pos.Api; el análisis no es válido.");

        Assert.True(
            violations.Count == 0,
            "Todo Command/Query CQRS construido en Pos.Api debe usar argumentos nombrados " +
            "(NombreParametro: valor) para evitar mapeos posicionales silenciosos:\n" +
            string.Join("\n", violations));
    }
}
