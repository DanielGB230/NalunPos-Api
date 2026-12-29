using Microsoft.CodeAnalysis.CSharp;
using Pos.Architecture.Tests.Support;
using Xunit;

namespace Pos.Architecture.Tests;

/// <summary>
/// F1.OC.1-API: ningún <c>IQuery</c>/<c>ICommand</c> puede devolver tuplas.
/// System.Text.Json no serializa los campos de una tupla, por lo que un contrato HTTP
/// que declare <c>PagedResult&lt;T&gt;</c> debe devolver <c>Result&lt;PagedResult&lt;T&gt;&gt;</c>
/// (o el DTO concreto), nunca <c>Result&lt;(Items, TotalCount)&gt;</c>.
/// </summary>
public class CqrsTupleReturnGovernanceTests
{
    [Fact]
    public void No_Cqrs_Query_Or_Command_Returns_A_Tuple()
    {
        // Autoverificación del escáner con fuentes simuladas: detecta la tupla y acepta DTOs.
        const string simulatedTupleSource = """
            public record BadTupleQuery : IQuery<Result<(System.Collections.Generic.IReadOnlyList<string> Items, int TotalCount)>>;
            public record AnotherBadCommand : ICommand<(string Name, int Count)>;
            public record GoodQuery : IQuery<Result<Page>>;
            public record UnrelatedType { public (string, int) Pair { get; init; } }
            """;
        const string simulatedTupleWrapperSource = """
            public record BadWrappedQuery : IQuery<Result<(string Items, int TotalCount)>>;
            """;

        var simulatedRoot = CSharpSyntaxTree
            .ParseText(simulatedTupleSource, new CSharpParseOptions(LanguageVersion.Latest))
            .GetRoot();
        var simulatedViolations = CqrsTupleReturnSyntaxScanner.FindTupleResponses(simulatedRoot, "Simulated.cs");

        Assert.Contains(
            simulatedViolations,
            violation => violation.TypeName == "BadTupleQuery" &&
                         violation.LineNumber == 1 &&
                         violation.BaseType.Contains("IQuery", StringComparison.Ordinal));
        Assert.Contains(
            simulatedViolations,
            violation => violation.TypeName == "AnotherBadCommand" &&
                         violation.LineNumber == 2 &&
                         violation.BaseType.Contains("ICommand", StringComparison.Ordinal));
        Assert.DoesNotContain(simulatedViolations, violation => violation.TypeName == "GoodQuery");
        Assert.DoesNotContain(simulatedViolations, violation => violation.TypeName == "UnrelatedType");

        var wrappedRoot = CSharpSyntaxTree
            .ParseText(simulatedTupleWrapperSource, new CSharpParseOptions(LanguageVersion.Latest))
            .GetRoot();
        var wrappedViolations = CqrsTupleReturnSyntaxScanner.FindTupleResponses(wrappedRoot, "Simulated.cs");
        Assert.Contains(wrappedViolations, violation => violation.TypeName == "BadWrappedQuery");

        // 1) Guard sintáctico sobre todo Pos.Application.
        SourceTreeIndex.EnsureNoSyntaxErrors();
        var syntaxFailures = new List<string>();

        foreach (var file in SourceTreeIndex.ApplicationAndApi.Files)
        {
            foreach (var violation in CqrsTupleReturnSyntaxScanner.FindTupleResponses(file.Root, file.FilePath))
            {
                string relativePath = Path.GetRelativePath(SolutionDirectory.Root, violation.FilePath);
                syntaxFailures.Add(
                    $"{relativePath}:{violation.LineNumber}: '{violation.TypeName}' devuelve una tupla en '{violation.BaseType}'.");
            }
        }

        Assert.True(
            syntaxFailures.Count == 0,
            "Ningún IQuery/ICommand puede devolver una tupla (System.Text.Json no serializa sus campos):\n" +
            string.Join("\n", syntaxFailures));

        // 2) Guard por reflexión sobre los tipos CQRS reales compilados.
        var reflectionFailures = new List<string>();
        var messages = CqrsTypeCatalog.GetQueries().Concat(CqrsTypeCatalog.GetCommands()).ToList();
        Assert.NotEmpty(messages);

        foreach (Type messageType in messages)
        {
            foreach (Type implemented in messageType.GetInterfaces())
            {
                if (!implemented.IsGenericType)
                {
                    continue;
                }

                Type definition = implemented.GetGenericTypeDefinition();
                if (definition != typeof(Pos.Application.Common.Interfaces.IQuery<>) &&
                    definition != typeof(Pos.Application.Common.Interfaces.ICommand<>))
                {
                    continue;
                }

                Type responseType = implemented.GetGenericArguments()[0];
                if (ContainsTuple(responseType))
                {
                    reflectionFailures.Add(
                        $"'{messageType.FullName}' implementa '{implemented}' cuyo tipo de respuesta contiene una tupla.");
                }
            }
        }

        Assert.True(
            reflectionFailures.Count == 0,
            "Ningún IQuery/ICommand puede devolver una tupla:\n" + string.Join("\n", reflectionFailures));
    }

    private static bool ContainsTuple(Type type)
    {
        if (type == typeof(ValueTuple) || type == typeof(Tuple))
        {
            return true;
        }

        if (type.IsArray)
        {
            return ContainsTuple(type.GetElementType()!);
        }

        if (type.IsGenericType)
        {
            Type definition = type.GetGenericTypeDefinition();
            if (definition == typeof(ValueTuple<>) ||
                definition == typeof(Tuple<>) ||
                definition.FullName?.StartsWith("System.ValueTuple`", StringComparison.Ordinal) == true ||
                definition.FullName?.StartsWith("System.Tuple`", StringComparison.Ordinal) == true)
            {
                return true;
            }

            foreach (Type argument in type.GetGenericArguments())
            {
                if (ContainsTuple(argument))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
