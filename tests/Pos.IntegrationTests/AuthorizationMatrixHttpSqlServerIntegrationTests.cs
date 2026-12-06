using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.Testing;
using Pos.Domain.Entities;
using Pos.IntegrationTests.Fixtures;
using Xunit;
using Xunit.Abstractions;

namespace Pos.IntegrationTests;

/// <summary>
/// F1.J.0.b.3: verificación HTTP exhaustiva de la matriz de autorización publicada en el ADR 0039.
/// </summary>
/// <remarks>
/// Los casos se generan leyendo la matriz (no se escriben a mano). Cada fila se ejecuta contra
/// SQL Server real: <c>[HasPermission]</c> sin token debe responder 401 y con un usuario
/// autenticado sin el permiso debe responder 403; <c>[AuthenticatedOnly]</c> y
/// <c>[PublicUseCase]</c> deben alcanzar su caso de uso sin exigir permisos; <c>[AllowAnonymous]</c>
/// debe responder 200. La prueba de cobertura compara las filas leídas con el resumen de la propia
/// matriz para demostrar que se ejercita el 100%.
/// </remarks>
[Collection("IntegrationTests")]
public class AuthorizationMatrixHttpSqlServerIntegrationTests : IAsyncLifetime, IDisposable
{
    private const string BeginMarker = "<!-- BEGIN AUTHORIZATION MATRIX -->";
    private const string EndMarker = "<!-- END AUTHORIZATION MATRIX -->";

    private readonly MsSqlTestFixture _fixture;
    private readonly ITestOutputHelper _output;
    private MsSqlWebApplicationFactory _factory = null!;
    private HttpClient _anonymous = null!;
    private HttpClient _authenticated = null!;
    private User _user = null!;

    public AuthorizationMatrixHttpSqlServerIntegrationTests(MsSqlTestFixture fixture, ITestOutputHelper output)
    {
        _fixture = fixture;
        _output = output;
    }

    public async Task InitializeAsync()
    {
        _factory = new MsSqlWebApplicationFactory(_fixture.ConnectionString);

        // Fuerza el arranque del host (migración ya aplicada por MsSqlTestFixture y siembra
        // determinista del SuperAdmin) antes de emitir tokens reales contra SQL Server.
        _ = _factory.Services;

        var (client, user, _) = await AuthenticatedClientFactory.CreateAuthenticatedClientAsync(
            _factory,
            permissions: []);

        _authenticated = client;
        _user = user;

        _anonymous = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });
        _anonymous.DefaultRequestHeaders.Add("X-Forwarded-For", $"10.250.0.{Random.Shared.Next(1, 250)}");
    }

    public async Task DisposeAsync()
    {
        _anonymous?.Dispose();
        _authenticated?.Dispose();

        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }
    }

    public void Dispose()
    {
        _anonymous?.Dispose();
        _authenticated?.Dispose();
        _factory?.Dispose();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void Matrix_IsFullyCoveredByTheGeneratedCases()
    {
        var (rows, summary) = ReadMatrix();

        Assert.NotEmpty(rows);
        Assert.Equal(summary.TotalRows, rows.Count);
        Assert.Equal(summary.HasPermission, rows.Count(row => row.Protection == "HasPermission"));
        Assert.Equal(summary.AuthenticatedOnly, rows.Count(row => row.Protection == "AuthenticatedOnly"));
        Assert.Equal(summary.PublicUseCase, rows.Count(row => row.Protection == "PublicUseCase"));
        Assert.Equal(summary.AllowAnonymous, rows.Count(row => row.Protection == "AllowAnonymous"));
        Assert.Equal(summary.Unprotected, rows.Count(row => row.Protection == "MISSING"));

        // La matriz debe cubrir explícitamente los dominios exigidos por el bloque.
        Assert.Contains(rows, row => row.Route.Contains("/products", StringComparison.Ordinal));
        Assert.Contains(rows, row => row.Route.Contains("/customers", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AllMatrixRows_EnforceDocumentedProtection()
    {
        var (rows, _) = ReadMatrix();
        var processed = new HashSet<string>(StringComparer.Ordinal);
        var failures = new List<string>();

        foreach (var row in rows)
        {
            string key = $"{row.HttpMethod} {row.Route} {row.UseCase}";
            Assert.True(processed.Add(key), $"La fila '{key}' está duplicada en la matriz.");

            try
            {
                await AssertRowAsync(row);
                _output.WriteLine($"OK  {row.Protection,-17} {row.HttpMethod,-6} /{row.Route}");
            }
            catch (Exception exception)
            {
                failures.Add($"{key}: {exception.Message}");
                _output.WriteLine($"FAIL {row.Protection,-16} {row.HttpMethod,-6} /{row.Route}: {exception.Message}");
            }
        }

        Assert.True(
            processed.Count == rows.Count,
            $"Cobertura incompleta: {processed.Count}/{rows.Count} filas ejercitadas.");

        Assert.True(
            failures.Count == 0,
            $"Fallaron {failures.Count} filas de la matriz:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    private async Task AssertRowAsync(MatrixRow row)
    {
        string path = BuildPath(row, _user.Id);
        Type? bodyType = ResolveBodyType(row);
        bool? isActive = ResolveIsActive(row.UseCase);
        JsonNode? body = bodyType is null ? null : BuildBody(bodyType, isActive);

        switch (row.Protection)
        {
            case "HasPermission":
                await AssertStatusAsync(_anonymous, row.HttpMethod, path, body, HttpStatusCode.Unauthorized);
                await AssertStatusAsync(_authenticated, row.HttpMethod, path, body, HttpStatusCode.Forbidden);
                break;

            case "AuthenticatedOnly":
                await AssertStatusAsync(_anonymous, row.HttpMethod, path, body, HttpStatusCode.Unauthorized);
                var authenticatedResponse = await SendAsync(_authenticated, row.HttpMethod, path, body);
                Assert.True(
                    authenticatedResponse.StatusCode is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.InternalServerError),
                    $"{row.HttpMethod} {path}: AuthenticatedOnly devolvió {(int)authenticatedResponse.StatusCode} con un usuario autenticado sin permisos.");
                _output.WriteLine($"    AuthenticatedOnly observado: {(int)authenticatedResponse.StatusCode} {authenticatedResponse.StatusCode}");
                break;

            case "PublicUseCase":
                var publicResponse = await SendAsync(_anonymous, row.HttpMethod, path, body);
                Assert.True(
                    publicResponse.StatusCode is not (HttpStatusCode.Forbidden or HttpStatusCode.InternalServerError),
                    $"{row.HttpMethod} {path}: PublicUseCase devolvió {(int)publicResponse.StatusCode} sin token.");
                _output.WriteLine($"    PublicUseCase observado: {(int)publicResponse.StatusCode} {publicResponse.StatusCode}");
                break;

            case "AllowAnonymous":
                await AssertStatusAsync(_anonymous, row.HttpMethod, path, body, HttpStatusCode.OK);
                break;

            default:
                Assert.Fail($"{row.HttpMethod} {path}: protección desconocida '{row.Protection}'.");
                break;
        }
    }

    private static async Task AssertStatusAsync(
        HttpClient client,
        string method,
        string path,
        JsonNode? body,
        HttpStatusCode expected)
    {
        var response = await SendAsync(client, method, path, body);
        string payload = await response.Content.ReadAsStringAsync();

        Assert.True(
            response.StatusCode == expected,
            $"{method} {path}: se esperaba {(int)expected} {expected} y se obtuvo {(int)response.StatusCode} {response.StatusCode}. Body: {Truncate(payload)}");
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, string method, string path, JsonNode? body)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path);

        if (body is not null)
        {
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        }

        return await client.SendAsync(request);
    }

    private static string BuildPath(MatrixRow row, Guid authenticatedUserId)
    {
        // La matriz publica la ruta como 'api/v{version}/...': el marcador es el valor de la
        // versión, no un segmento literal. La versión soportada por la API es 1.
        string route = row.Route.Replace("{version}", "1", StringComparison.Ordinal);

        route = Regex.Replace(route, @"\{([^}]+)\}", match =>
        {
            // La matriz conserva las restricciones de ruta ('{id:guid}'); el nombre del
            // parámetro es la parte anterior a ':'.
            string parameterName = match.Groups[1].Value.Split(':', 2)[0];
            return parameterName.Equals("userId", StringComparison.OrdinalIgnoreCase)
                ? authenticatedUserId.ToString()
                : Guid.NewGuid().ToString();
        });

        return "/" + route.TrimStart('/');
    }

    private static Type? ResolveBodyType(MatrixRow row)
    {
        Type? controllerType = typeof(Program).Assembly.GetTypes()
            .SingleOrDefault(type =>
                type.Name == row.Controller &&
                typeof(ControllerBase).IsAssignableFrom(type));

        Assert.NotNull(controllerType);

        MethodInfo? action = controllerType!.GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(candidate => candidate.Name == row.Action)
            .FirstOrDefault(candidate =>
                candidate.GetCustomAttributes<HttpMethodAttribute>()
                    .Any(attribute => attribute.HttpMethods.Contains(row.HttpMethod, StringComparer.OrdinalIgnoreCase)));

        Assert.NotNull(action);

        ParameterInfo? bodyParameter = action!.GetParameters()
            .FirstOrDefault(parameter => parameter.GetCustomAttribute<FromBodyAttribute>() is not null);

        return bodyParameter?.ParameterType;
    }

    private static bool? ResolveIsActive(string useCase)
    {
        if (useCase.Contains("Activate", StringComparison.Ordinal))
        {
            return true;
        }

        if (useCase.Contains("Deactivate", StringComparison.Ordinal) ||
            useCase.Contains("Suspend", StringComparison.Ordinal))
        {
            return false;
        }

        return null;
    }

    private static JsonObject BuildBody(Type bodyType, bool? isActive)
    {
        var constructor = bodyType.GetConstructors(BindingFlags.Public | BindingFlags.Instance)
            .OrderByDescending(candidate => candidate.GetParameters().Length)
            .First();

        var body = new JsonObject();

        foreach (var parameter in constructor.GetParameters())
        {
            string propertyName = JsonNamingPolicy.CamelCase.ConvertName(parameter.Name!);

            if (isActive.HasValue &&
                string.Equals(parameter.Name, "IsActive", StringComparison.OrdinalIgnoreCase))
            {
                body[propertyName] = isActive.Value;
                continue;
            }

            body[propertyName] = BuildValue(parameter.ParameterType);
        }

        return body;
    }

    private static JsonNode? BuildValue(Type type)
    {
        Type? nullable = Nullable.GetUnderlyingType(type);
        if (nullable is not null)
        {
            return null;
        }

        if (type == typeof(string))
        {
            return JsonValue.Create("x");
        }

        if (type == typeof(Guid))
        {
            return JsonValue.Create(Guid.NewGuid());
        }

        if (type == typeof(bool))
        {
            return JsonValue.Create(false);
        }

        if (type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(byte))
        {
            return JsonValue.Create(1);
        }

        if (type == typeof(decimal) || type == typeof(double) || type == typeof(float))
        {
            return JsonValue.Create(1);
        }

        if (type == typeof(DateTime))
        {
            return JsonValue.Create(DateTime.UtcNow);
        }

        if (type == typeof(DateTimeOffset))
        {
            return JsonValue.Create(DateTimeOffset.UtcNow);
        }

        if (type.IsEnum)
        {
            return JsonValue.Create(Enum.GetNames(type)[0]);
        }

        if (typeof(System.Collections.IEnumerable).IsAssignableFrom(type) && type != typeof(string))
        {
            return new JsonArray();
        }

        if (type.IsClass)
        {
            return BuildBody(type, isActive: null);
        }

        return null;
    }

    internal static List<MatrixRow> ReadMatrixRows() => ReadMatrix().Rows;

    private static (List<MatrixRow> Rows, MatrixSummary Summary) ReadMatrix()
    {
        string adrPath = FindAdrPath();
        string adr = File.ReadAllText(adrPath);

        int begin = adr.IndexOf(BeginMarker, StringComparison.Ordinal);
        Assert.True(begin >= 0, $"El ADR no contiene el marcador '{BeginMarker}'.");
        begin += BeginMarker.Length;

        int end = adr.IndexOf(EndMarker, begin, StringComparison.Ordinal);
        Assert.True(end >= 0, $"El ADR no contiene el marcador '{EndMarker}'.");

        string section = adr[begin..end];
        MatrixSummary summary = ParseSummary(section);

        var rows = new List<MatrixRow>();

        foreach (string rawLine in section.Split('\n'))
        {
            string line = rawLine.Trim();
            if (!line.StartsWith('|') || line.StartsWith("|---", StringComparison.Ordinal))
            {
                continue;
            }

            string[] cells = line.Split('|', StringSplitOptions.None)
                .Select(cell => cell.Trim())
                .ToArray();

            if (cells.Length < 9)
            {
                continue;
            }

            if (!int.TryParse(cells[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
            {
                continue;
            }

            string endpoint = cells[2];
            string controllerAction = cells[3];

            int space = endpoint.IndexOf(' ');
            Assert.True(space > 0, $"Endpoint inválido en la matriz: '{endpoint}'.");

            int dot = controllerAction.IndexOf('.');
            Assert.True(dot > 0, $"Controlador.Acción inválido en la matriz: '{controllerAction}'.");

            rows.Add(new MatrixRow(
                Controller: controllerAction[..dot],
                Action: controllerAction[(dot + 1)..],
                HttpMethod: endpoint[..space],
                Route: endpoint[(space + 1)..].TrimStart('/'),
                UseCase: cells[4],
                Protection: cells[5],
                Permission: cells[6],
                Scope: cells[7],
                Anonymous: cells[8]));
        }

        return (rows, summary);
    }

    private static MatrixSummary ParseSummary(string section)
    {
        string summaryLine = section
            .Split('\n')
            .First(line => line.Contains("**Resumen:**", StringComparison.Ordinal));

        int totalRows = ParseCount(summaryLine, @"(\d+) filas");
        int hasPermission = ParseCount(summaryLine, @"(\d+) con `\[HasPermission\]`");
        int authenticatedOnly = ParseCount(summaryLine, @"(\d+) `\[AuthenticatedOnly\]`");
        int publicUseCase = ParseCount(summaryLine, @"(\d+) `\[PublicUseCase\]`");
        int allowAnonymous = ParseCount(summaryLine, @"(\d+) `\[AllowAnonymous\]`");
        int unprotected = ParseCount(summaryLine, @"(\d+) sin prote");

        return new MatrixSummary(totalRows, hasPermission, authenticatedOnly, publicUseCase, allowAnonymous, unprotected);
    }

    private static int ParseCount(string source, string pattern)
    {
        Match match = Regex.Match(source, pattern, RegexOptions.CultureInvariant);
        Assert.True(match.Success, $"No se pudo leer el conteo '{pattern}' del resumen de la matriz.");
        return int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
    }

    private static string FindAdrPath()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Pos.slnx")))
        {
            directory = directory.Parent;
        }

        Assert.True(directory is not null, "No se encontró la raíz del repositorio que contiene Pos.slnx.");

        string adrDirectory = Path.Combine(directory!.FullName, "docs", "architecture", "adr");
        string[] matches = Directory.GetFiles(adrDirectory, "0039-*.md");

        Assert.True(matches.Length == 1, $"Se esperaba exactamente un ADR 0039 en {adrDirectory}, se encontraron {matches.Length}.");
        return matches[0];
    }

    private static string Truncate(string value)
        => value.Length <= 512 ? value : value[..512] + "...";

    internal sealed record MatrixRow(
        string Controller,
        string Action,
        string HttpMethod,
        string Route,
        string UseCase,
        string Protection,
        string Permission,
        string Scope,
        string Anonymous);

    private sealed record MatrixSummary(
        int TotalRows,
        int HasPermission,
        int AuthenticatedOnly,
        int PublicUseCase,
        int AllowAnonymous,
        int Unprotected);
}
