using Pos.Architecture.Tests.Support;
using Xunit;

namespace Pos.Architecture.Tests;

/// <summary>
/// F1.J.0.b.3: [UseCase&lt;T&gt;] es el contrato explícito entre una acción y IDispatcher.
/// Roslyn impide que el metadato diverja del cuerpo real de la acción.
/// </summary>
public class UseCaseAttributeContractTests
{
    [Fact]
    public void ControllerActions_UseCaseAttributes_MatchConstructedAndDispatchedUseCases()
    {
        var actions = ControllerUseCaseScanner.Scan(SourceTreeIndex.ForDirectory(SolutionDirectory.PosApi));
        var failures = ControllerUseCaseScanner.FindMismatches(actions);

        Assert.Contains(actions, action => action.DispatchedUseCases.Count > 0);
        Assert.True(
            failures.Count == 0,
            "El metadato [UseCase<T>] no coincide con los casos de uso construidos y despachados:" +
            Environment.NewLine + string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public void RoslynScanner_SimulatedMismatchAndMissingAttribute_AreDetected()
    {
        const string source = """
            using Pos.Application.Common.Attributes;

            public sealed class SimulatedController : ControllerBase
            {
                [UseCase<FirstCommand>]
                [HttpPost("mismatch")]
                public async Task<IActionResult> Mismatch()
                {
                    var command = new SecondCommand();
                    return Ok(await _dispatcher.SendAsync(command));
                }

                [HttpPost("missing")]
                public async Task<IActionResult> MissingAttribute()
                {
                    return Ok(await _dispatcher.SendAsync(new ThirdCommand()));
                }
            }
            """;

        var actions = ControllerUseCaseScanner.ScanSource(source, "SimulatedController.cs");
        var failures = ControllerUseCaseScanner.FindMismatches(actions);

        Assert.Contains(
            failures,
            failure => failure.Contains("SimulatedController.Mismatch", StringComparison.Ordinal) &&
                       failure.Contains("FirstCommand", StringComparison.Ordinal) &&
                       failure.Contains("SecondCommand", StringComparison.Ordinal));
        Assert.Contains(
            failures,
            failure => failure.Contains("SimulatedController.MissingAttribute", StringComparison.Ordinal) &&
                       failure.Contains("sin declarar [UseCase<T>]", StringComparison.Ordinal) &&
                       failure.Contains("ThirdCommand", StringComparison.Ordinal));
    }
}
