using Pos.Architecture.Tests.Support;
using Xunit;

namespace Pos.Architecture.Tests;

/// <summary>
/// Matriz reproducible de autorización (F1.J.0.b): endpoint × protección × permiso × ámbito.
/// La fuente es el código real (Roslyn + reflexión); el ADR 0039 la publica entre marcadores y
/// esta prueba falla si la matriz del ADR se desvía del código.
/// </summary>
public class AuthorizationMatrixTests
{
    private const string BeginMarker = "<!-- BEGIN AUTHORIZATION MATRIX -->";
    private const string EndMarker = "<!-- END AUTHORIZATION MATRIX -->";

    [Fact]
    public void Matrix_MustNotContain_UseCasesWithoutProtection()
    {
        var rows = AuthorizationMatrixGenerator.BuildRows();

        Assert.NotEmpty(rows);

        var unprotected = rows
            .Where(row => row.Protection == AuthorizationMatrixGenerator.MissingProtection)
            .Select(row => $"{row.HttpMethod} /{row.Route} ({row.Controller}.{row.Action}) -> {row.UseCase}")
            .ToList();

        Assert.True(
            unprotected.Count == 0,
            "Todo endpoint debe declarar [HasPermission], [AuthenticatedOnly] o [PublicUseCase] " +
            "(o estar en la lista blanca de [AllowAnonymous]):\n" + string.Join("\n", unprotected));
    }

    [Fact]
    public void Matrix_MustMatch_Adr0039Snapshot()
    {
        string generated = Normalize(AuthorizationMatrixGenerator.GenerateDocument());
        string adrPath = FindAdrPath();
        string adr = File.ReadAllText(adrPath);
        string embedded = Normalize(ExtractMatrixSection(adr));

        Assert.True(
            string.Equals(generated, embedded, StringComparison.Ordinal),
            $"La matriz publicada en {Path.GetFileName(adrPath)} no coincide con el código. " +
            "Regenere con scripts/generate-authorization-matrix.ps1.");
    }

    [Fact]
    public void Matrix_RegenerationScript_CanWriteOutput()
    {
        string? outputPath = Environment.GetEnvironmentVariable("POS_AUTHORIZATION_MATRIX_OUT");
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            return;
        }

        File.WriteAllText(outputPath, AuthorizationMatrixGenerator.GenerateDocument());
    }

    private static string Normalize(string value)
        => value.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd();

    private static string FindAdrPath()
    {
        string adrDirectory = Path.Combine(SolutionDirectory.Root, "docs", "architecture", "adr");
        var matches = Directory.GetFiles(adrDirectory, "0039-*.md");
        Assert.True(matches.Length == 1, $"Se esperaba exactamente un ADR 0039 en {adrDirectory}, se encontraron {matches.Length}.");
        return matches[0];
    }

    private static string ExtractMatrixSection(string adr)
    {
        int begin = adr.IndexOf(BeginMarker, StringComparison.Ordinal);
        Assert.True(begin >= 0, $"El ADR no contiene el marcador '{BeginMarker}'.");
        begin += BeginMarker.Length;

        int end = adr.IndexOf(EndMarker, begin, StringComparison.Ordinal);
        Assert.True(end >= 0, $"El ADR no contiene el marcador '{EndMarker}'.");

        return adr[begin..end].Trim();
    }
}
