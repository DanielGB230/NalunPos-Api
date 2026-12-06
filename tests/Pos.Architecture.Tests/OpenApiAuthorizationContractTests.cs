using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Pos.Architecture.Tests.Support;
using Xunit;

namespace Pos.Architecture.Tests;

/// <summary>
/// F1.J.0.b.2: el contrato OpenAPI versionado debe declarar las respuestas de autorización
/// exactamente donde las exige la matriz del ADR 0039.
/// </summary>
/// <remarks>
/// Regla de derivación (idéntica a <c>AuthorizationResponsesOperationTransformer</c>):
/// <list type="bullet">
/// <item><c>[HasPermission]</c> → <c>401</c> y <c>403</c>.</item>
/// <item><c>[AuthenticatedOnly]</c> → <c>401</c>.</item>
/// <item><c>[PublicUseCase]</c> → ninguna respuesta de autorización, salvo los flujos de
/// autenticación cuyo fallo de credenciales/estado ya está probado por HTTP: login y refresh
/// (<c>401</c> y <c>403</c>) y logout (<c>401</c>).</item>
/// <item><c>[AllowAnonymous]</c> → ninguna respuesta de autorización.</item>
/// </list>
/// Los endpoints compartidos por dos casos de uso (activar/desactivar) unen sus protecciones.
/// </remarks>
public class OpenApiAuthorizationContractTests
{
    private static readonly HashSet<string> s_publicAuthenticationWithForbidden = new(StringComparer.Ordinal)
    {
        "LoginCommand",
        "RefreshTokenCommand"
    };

    private static readonly HashSet<string> s_publicAuthenticationWithUnauthorized = new(StringComparer.Ordinal)
    {
        "LoginCommand",
        "RefreshTokenCommand",
        "LogoutCommand"
    };

    [Fact]
    public void OpenApiSnapshot_DeclaresAuthorizationResponses_ExactlyAsMatrixRequires()
    {
        List<AuthorizationMatrixRow> rows = AuthorizationMatrixGenerator.BuildRows();
        Dictionary<(string Method, string Path), JsonObject> operations = ReadSnapshotOperations();
        Dictionary<(string Method, string Path), (bool Unauthorized, bool Forbidden)> expected = BuildExpectations(rows);

        var failures = new List<string>();

        foreach (KeyValuePair<(string Method, string Path), (bool Unauthorized, bool Forbidden)> entry in expected)
        {
            if (!operations.TryGetValue(entry.Key, out JsonObject? operation))
            {
                failures.Add($"Falta la operación {entry.Key.Method} {entry.Key.Path} en el snapshot OpenAPI.");
                continue;
            }

            bool hasUnauthorized = operation["responses"]?["401"] is not null;
            bool hasForbidden = operation["responses"]?["403"] is not null;

            if (hasUnauthorized != entry.Value.Unauthorized)
            {
                failures.Add(
                    $"{entry.Key.Method} {entry.Key.Path}: se esperaba 401={entry.Value.Unauthorized} y el snapshot declara 401={hasUnauthorized}.");
            }

            if (hasForbidden != entry.Value.Forbidden)
            {
                failures.Add(
                    $"{entry.Key.Method} {entry.Key.Path}: se esperaba 403={entry.Value.Forbidden} y el snapshot declara 403={hasForbidden}.");
            }
        }

        foreach ((string Method, string Path) key in operations.Keys.Except(expected.Keys))
        {
            failures.Add($"La operación {key.Method} {key.Path} no está publicada en la matriz del ADR 0039.");
        }

        Assert.True(
            failures.Count == 0,
            "El contrato OpenAPI no coincide con la matriz de autorización del ADR 0039:" +
            Environment.NewLine + string.Join(Environment.NewLine, failures));
    }

    private static Dictionary<(string Method, string Path), (bool Unauthorized, bool Forbidden)> BuildExpectations(
        List<AuthorizationMatrixRow> rows)
    {
        var expected = new Dictionary<(string Method, string Path), (bool Unauthorized, bool Forbidden)>();

        foreach (AuthorizationMatrixRow row in rows)
        {
            (bool unauthorized, bool forbidden) = ExpectedResponses(row);
            var key = (row.HttpMethod, ToOpenApiPath(row.Route));

            if (expected.TryGetValue(key, out (bool Unauthorized, bool Forbidden) current))
            {
                expected[key] = (current.Unauthorized || unauthorized, current.Forbidden || forbidden);
            }
            else
            {
                expected[key] = (unauthorized, forbidden);
            }
        }

        return expected;
    }

    private static (bool Unauthorized, bool Forbidden) ExpectedResponses(AuthorizationMatrixRow row)
    {
        return row.Protection switch
        {
            "HasPermission" => (true, true),
            "AuthenticatedOnly" => (true, false),
            "PublicUseCase" => (
                s_publicAuthenticationWithUnauthorized.Contains(row.UseCase),
                s_publicAuthenticationWithForbidden.Contains(row.UseCase)),
            "AllowAnonymous" => (false, false),
            _ => throw new InvalidOperationException(
                $"Protección desconocida '{row.Protection}' para {row.HttpMethod} /{row.Route}.")
        };
    }

    private static Dictionary<(string Method, string Path), JsonObject> ReadSnapshotOperations()
    {
        string snapshotPath = Path.Combine(SolutionDirectory.Root, "docs", "api", "openapi.v1.json");
        JsonObject document = JsonNode.Parse(File.ReadAllText(snapshotPath))!.AsObject();
        JsonObject paths = document["paths"]!.AsObject();

        var operations = new Dictionary<(string Method, string Path), JsonObject>();

        foreach (KeyValuePair<string, JsonNode?> pathEntry in paths)
        {
            if (pathEntry.Value is not JsonObject pathItem)
            {
                continue;
            }

            foreach (string method in new[] { "get", "post", "put", "patch", "delete", "head", "options" })
            {
                if (pathItem[method] is JsonObject operation)
                {
                    operations[(method.ToUpperInvariant(), pathEntry.Key)] = operation;
                }
            }
        }

        return operations;
    }

    private static string ToOpenApiPath(string route)
    {
        string path = route.Replace("{version}", "1", StringComparison.Ordinal);
        path = Regex.Replace(path, @"\{([^}:]+):[^}]+\}", "{$1}", RegexOptions.CultureInvariant);
        return "/" + path.TrimStart('/');
    }
}
