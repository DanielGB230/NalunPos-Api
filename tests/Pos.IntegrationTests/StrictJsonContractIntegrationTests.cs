using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Pos.Api.Contracts.Requests;
using Pos.Application.Authentication.Commands.Login;
using Pos.Application.Common.Authorization;
using Pos.IntegrationTests.Fixtures;

namespace Pos.IntegrationTests;

/// <summary>
/// Contrato de entrada JSON estricto (F1.J.0).
/// </summary>
/// <remarks>
/// El mecanismo vive en un único lugar (<c>Program.AddControllers().AddJsonOptions</c>):
/// <list type="bullet">
///   <item><c>UnmappedMemberHandling.Disallow</c>: un campo desconocido rechaza el body.</item>
///   <item><c>RespectRequiredConstructorParameters</c>: un parámetro de constructor no nullable
///   y sin valor por defecto debe estar presente; <c>{}</c> ya no enlaza <c>false</c>/<c>0</c>/<c>null</c>.</item>
/// </list>
/// Estas pruebas recorren todos los endpoints de escritura con body para demostrar que el
/// comportamiento es uniforme y que la respuesta es un ProblemDetails 400.
/// </remarks>
[Collection("IntegrationTests")]
public class StrictJsonContractIntegrationTests : IClassFixture<CustomWebApplicationFactory>
{
    private static int _ipCounter;

    private readonly CustomWebApplicationFactory _factory;

    public StrictJsonContractIntegrationTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
    }

    /// <summary>
    /// Todos los endpoints de escritura con <c>[FromBody]</c> del API. Cada entrada se invoca
    /// con <c>{}</c>: el body no puede enlazar valores por defecto.
    /// </summary>
    public static TheoryData<string, string> WriteEndpointsWithBody => new()
    {
        // Auth
        { "POST", "/api/v1/auth/login" },

        // Branches
        { "POST", "/api/v1/branches" },
        { "PATCH", $"/api/v1/branches/{Guid.NewGuid()}" },
        { "PATCH", $"/api/v1/branches/{Guid.NewGuid()}/status" },

        // Cash registers
        { "POST", "/api/v1/cash-registers" },
        { "POST", $"/api/v1/cash-registers/{Guid.NewGuid()}/sessions/open" },
        { "POST", $"/api/v1/cash-registers/sessions/{Guid.NewGuid()}/close" },

        // Categories
        { "POST", "/api/v1/categories" },
        { "PATCH", $"/api/v1/categories/{Guid.NewGuid()}" },
        { "PATCH", $"/api/v1/categories/{Guid.NewGuid()}/status" },

        // Customers
        { "POST", "/api/v1/customers" },
        { "PATCH", $"/api/v1/customers/{Guid.NewGuid()}" },
        { "PATCH", $"/api/v1/customers/{Guid.NewGuid()}/status" },

        // Inventory
        { "POST", "/api/v1/inventory/movements" },

        // Invoices
        { "POST", "/api/v1/invoices" },

        // Notifications
        { "POST", "/api/v1/notifications" },

        // Payments
        { "POST", "/api/v1/payments" },

        // POS devices
        { "POST", "/api/v1/pos-devices" },

        // Products
        { "POST", "/api/v1/products" },
        { "PATCH", $"/api/v1/products/{Guid.NewGuid()}" },
        { "PATCH", $"/api/v1/products/{Guid.NewGuid()}/price" },
        { "PATCH", $"/api/v1/products/{Guid.NewGuid()}/status" },

        // Purchase orders
        { "POST", "/api/v1/purchase-orders" },
        { "PATCH", $"/api/v1/purchase-orders/{Guid.NewGuid()}/receive" },

        // Roles
        { "POST", "/api/v1/roles" },

        // Sales
        { "POST", "/api/v1/sales" },

        // Stock adjustments / transfers
        { "POST", "/api/v1/stock-adjustments" },
        { "POST", "/api/v1/stock-transfers" },

        // Suppliers
        { "POST", "/api/v1/suppliers" },
        { "PATCH", $"/api/v1/suppliers/{Guid.NewGuid()}" },
        { "PATCH", $"/api/v1/suppliers/{Guid.NewGuid()}/status" },

        // Users
        { "POST", "/api/v1/users" },
        { "PATCH", $"/api/v1/users/{Guid.NewGuid()}" },
        { "PATCH", $"/api/v1/users/{Guid.NewGuid()}/role" },
        { "PATCH", $"/api/v1/users/{Guid.NewGuid()}/status" },

        // Warehouses
        { "POST", "/api/v1/warehouses" },

        // AI governance
        { "POST", "/api/v1/ai-governance/propose" },
        { "PATCH", $"/api/v1/ai-governance/{Guid.NewGuid()}/review" },

        // Platform (SuperAdmin)
        { "POST", "/api/v1/platform/outbox/dead-letter/reprocess" },
        { "POST", "/api/v1/platform/tenants" },
        { "PATCH", $"/api/v1/platform/tenants/{Guid.NewGuid()}/status" }
    };

    public static TheoryData<string, string> ChangeStatusEndpoints => new()
    {
        { "PATCH", $"/api/v1/branches/{Guid.NewGuid()}/status" },
        { "PATCH", $"/api/v1/categories/{Guid.NewGuid()}/status" },
        { "PATCH", $"/api/v1/customers/{Guid.NewGuid()}/status" },
        { "PATCH", $"/api/v1/products/{Guid.NewGuid()}/status" },
        { "PATCH", $"/api/v1/suppliers/{Guid.NewGuid()}/status" },
        { "PATCH", $"/api/v1/users/{Guid.NewGuid()}/status" },
        { "PATCH", $"/api/v1/platform/tenants/{Guid.NewGuid()}/status" }
    };

    [Theory]
    [MemberData(nameof(WriteEndpointsWithBody))]
    public async Task WriteEndpoint_WithEmptyObject_Returns400ProblemDetails(string method, string path)
    {
        using var client = await CreateClientForPathAsync(path);
        using var request = CreateJsonRequest(method, path, "{}");

        using var response = await client.SendAsync(request);

        await AssertStrictJsonRejectionAsync(response);
    }

    [Theory]
    [MemberData(nameof(ChangeStatusEndpoints))]
    public async Task ChangeStatusEndpoint_WithUnknownField_Returns400ProblemDetails(string method, string path)
    {
        using var client = await CreateClientForPathAsync(path);
        using var request = CreateJsonRequest(method, path, "{\"isActive\":true,\"unexpected\":\"value\"}");

        using var response = await client.SendAsync(request);

        await AssertStrictJsonRejectionAsync(response);
    }

    [Fact]
    public async Task Login_WithUnknownField_Returns400ProblemDetails()
    {
        using var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Forwarded-For", NextIp());

        using var request = CreateJsonRequest(
            "POST",
            "/api/v1/auth/login",
            "{\"email\":\"user@example.com\",\"password\":\"Password123!\",\"unexpected\":true}");

        using var response = await client.SendAsync(request);

        await AssertStrictJsonRejectionAsync(response);
    }

    [Fact]
    public async Task ChangeCategoryStatus_WithValidBody_IsNotRejectedByStrictJsonContract()
    {
        var (client, _, _) = await AuthenticatedClientFactory.CreateAuthenticatedClientAsync(
            _factory,
            permissions: [Permissions.Categories.Update]);

        using (client)
        {
            var response = await client.PatchAsJsonAsync(
                $"/api/v1/categories/{Guid.NewGuid()}/status",
                new { isActive = true });

            // El body es válido: la petición llega al handler y falla por el id inexistente
            // (404), no por el contrato JSON (400).
            response.StatusCode.Should().NotBe(HttpStatusCode.BadRequest);
            response.StatusCode.Should().NotBe(HttpStatusCode.UnsupportedMediaType);
        }
    }

    private async Task<HttpClient> CreateClientForPathAsync(string path)
    {
        if (path.StartsWith("/api/v1/platform/", StringComparison.Ordinal))
        {
            return await CreateSuperAdminClientAsync();
        }

        var (client, _, _) = await AuthenticatedClientFactory.CreateAuthenticatedClientAsync(_factory);
        return client;
    }

    private async Task<HttpClient> CreateSuperAdminClientAsync()
    {
        using var loginClient = _factory.CreateClient();
        loginClient.DefaultRequestHeaders.Add("X-Forwarded-For", NextIp());

        var loginResponse = await loginClient.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest("superadmin@test.com", "TestPassword123!"));

        loginResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var payload = await loginResponse.Content.ReadFromJsonAsync<LoginResponse>();
        payload.Should().NotBeNull();
        payload!.Token.Should().NotBeNullOrWhiteSpace();

        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Forwarded-For", NextIp());
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", payload.Token);
        return client;
    }

    private static string NextIp()
    {
        int value = Interlocked.Increment(ref _ipCounter);
        return $"198.18.{(value >> 8) & 0xFF}.{value & 0xFF}";
    }

    private static HttpRequestMessage CreateJsonRequest(string method, string path, string body) =>
        new(new HttpMethod(method), path)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };

    private static async Task AssertStrictJsonRejectionAsync(HttpResponseMessage response)
    {
        var json = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, $"body: {json}");
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json", $"body: {json}");

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        root.GetProperty("status").GetInt32().Should().Be(400);
        root.TryGetProperty("errors", out var errors).Should().BeTrue(
            "el ProblemDetails de enlace debe incluir 'errors'");
        errors.EnumerateObject().Should().NotBeEmpty(
            "el fallo de contrato debe identificar al menos un campo o el body");
    }
}
