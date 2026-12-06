using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Pos.IntegrationTests.Fixtures;
using Xunit;

namespace Pos.IntegrationTests;

/// <summary>
/// F1.J.0.b.2: el documento OpenAPI vivo debe declarar las respuestas de autorización
/// exactamente donde las exige la matriz publicada en el ADR 0039.
/// </summary>
/// <remarks>
/// A diferencia de la prueba de arquitectura, que valida el snapshot versionado, esta prueba
/// consulta <c>/openapi/v1.json</c> generado por la aplicación en ejecución. Reutiliza el parser
/// de la matriz de <see cref="AuthorizationMatrixHttpSqlServerIntegrationTests"/> para que la
/// fuente de verdad sea siempre el ADR y no una lista escrita a mano.
/// </remarks>
public class OpenApiAuthorizationContractIntegrationTests : IClassFixture<OpenApiTestWebApplicationFactory>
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

    private readonly OpenApiTestWebApplicationFactory _factory;

    public OpenApiAuthorizationContractIntegrationTests(OpenApiTestWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task LiveOpenApiDocument_DeclaresAuthorizationResponses_ExactlyAsPublishedMatrixRequires()
    {
        List<AuthorizationMatrixHttpSqlServerIntegrationTests.MatrixRow> rows =
            AuthorizationMatrixHttpSqlServerIntegrationTests.ReadMatrixRows();

        using HttpClient client = _factory.CreateClient();
        using HttpResponseMessage response = await client.GetAsync("/openapi/v1.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        string json = await response.Content.ReadAsStringAsync();
        JsonObject document = JsonNode.Parse(json)!.AsObject();
        Dictionary<(string Method, string Path), JsonObject> operations = ReadOperations(document);
        Dictionary<(string Method, string Path), (bool Unauthorized, bool Forbidden)> expected = BuildExpectations(rows);

        var failures = new List<string>();

        foreach (KeyValuePair<(string Method, string Path), (bool Unauthorized, bool Forbidden)> entry in expected)
        {
            if (!operations.TryGetValue(entry.Key, out JsonObject? operation))
            {
                failures.Add($"Falta la operación {entry.Key.Method} {entry.Key.Path} en el documento OpenAPI.");
                continue;
            }

            bool hasUnauthorized = operation["responses"]?["401"] is not null;
            bool hasForbidden = operation["responses"]?["403"] is not null;

            if (hasUnauthorized != entry.Value.Unauthorized)
            {
                failures.Add(
                    $"{entry.Key.Method} {entry.Key.Path}: se esperaba 401={entry.Value.Unauthorized} y el documento declara 401={hasUnauthorized}.");
            }

            if (hasForbidden != entry.Value.Forbidden)
            {
                failures.Add(
                    $"{entry.Key.Method} {entry.Key.Path}: se esperaba 403={entry.Value.Forbidden} y el documento declara 403={hasForbidden}.");
            }
        }

        foreach ((string Method, string Path) key in operations.Keys.Except(expected.Keys))
        {
            failures.Add($"La operación {key.Method} {key.Path} no está publicada en la matriz del ADR 0039.");
        }

        Assert.True(
            failures.Count == 0,
            "El documento OpenAPI vivo no coincide con la matriz de autorización del ADR 0039:" +
            Environment.NewLine + string.Join(Environment.NewLine, failures));
    }

    private static Dictionary<(string Method, string Path), (bool Unauthorized, bool Forbidden)> BuildExpectations(
        List<AuthorizationMatrixHttpSqlServerIntegrationTests.MatrixRow> rows)
    {
        var expected = new Dictionary<(string Method, string Path), (bool Unauthorized, bool Forbidden)>();

        foreach (AuthorizationMatrixHttpSqlServerIntegrationTests.MatrixRow row in rows)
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

    private static (bool Unauthorized, bool Forbidden) ExpectedResponses(
        AuthorizationMatrixHttpSqlServerIntegrationTests.MatrixRow row)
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

    private static Dictionary<(string Method, string Path), JsonObject> ReadOperations(JsonObject document)
    {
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
