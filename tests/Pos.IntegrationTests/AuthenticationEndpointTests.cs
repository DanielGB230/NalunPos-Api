using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Pos.Domain.Common;
using Pos.IntegrationTests.Fixtures;
using Xunit;
using Xunit.Abstractions;

namespace Pos.IntegrationTests;

[Collection("IntegrationTests")]
public class AuthenticationEndpointTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory;
    private readonly ITestOutputHelper _output;

    public AuthenticationEndpointTests(CustomWebApplicationFactory factory, ITestOutputHelper output)
    {
        _factory = factory;
        _output = output;
    }

    private static readonly HashSet<string> AllowedAnonymousEndpoints = new(StringComparer.OrdinalIgnoreCase)
    {
        "/api/v1/auth/login",
        "/api/v1/auth/refresh",
        "/api/v1/auth/register",
        "/health/live",
        "/health/ready"
    };

    [Fact]
    public async Task AllEndpoints_WhenCalledWithoutToken_ShouldReturn401Unauthorized_UnlessAllowAnonymous()
    {
        // Arrange
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        var endpointDataSource = _factory.Services.GetRequiredService<EndpointDataSource>();
        var routeEndpoints = endpointDataSource.Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<ControllerActionDescriptor>() != null)
            .ToList();

        var results = new List<(string Method, string RoutePattern, int StatusCode, bool HasAllowAnonymous, bool IsAuthorized)>();

        // Act
        foreach (var endpoint in routeEndpoints)
        {
            var descriptor = endpoint.Metadata.GetMetadata<ControllerActionDescriptor>();
            if (descriptor == null) continue;

            var httpMethodMetadata = endpoint.Metadata.GetMetadata<HttpMethodMetadata>();
            string httpMethod = (httpMethodMetadata != null && httpMethodMetadata.HttpMethods.Count > 0) ? httpMethodMetadata.HttpMethods[0] : "GET";

            string routePattern = "/" + endpoint.RoutePattern.RawText?.TrimStart('/');

            // Replace route parameters with dummy values for route matching
            string sampleUrl = routePattern;
            sampleUrl = System.Text.RegularExpressions.Regex.Replace(sampleUrl, @"\{id(?::[^}]+)?\}", Guid.NewGuid().ToString(), System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            sampleUrl = System.Text.RegularExpressions.Regex.Replace(sampleUrl, @"\{tenantId(?::[^}]+)?\}", Guid.NewGuid().ToString(), System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            sampleUrl = System.Text.RegularExpressions.Regex.Replace(sampleUrl, @"\{[^}]+}", "1");

            var request = new HttpRequestMessage(new HttpMethod(httpMethod), sampleUrl);

            // Execute HTTP call without token
            var response = await client.SendAsync(request);
            int statusCode = (int)response.StatusCode;

            bool hasAllowAnonymous = descriptor.EndpointMetadata.OfType<AllowAnonymousAttribute>().Any() ||
                                     descriptor.ControllerTypeInfo.GetCustomAttributes(typeof(AllowAnonymousAttribute), true).Length > 0;

            bool isAllowed = AllowedAnonymousEndpoints.Contains(routePattern) || hasAllowAnonymous;

            results.Add((httpMethod, routePattern, statusCode, isAllowed, statusCode == (int)HttpStatusCode.Unauthorized || (isAllowed && statusCode != (int)HttpStatusCode.Unauthorized)));
        }

        // Print Real Output Table for Audit
        _output.WriteLine("| HTTP Method | Endpoint Route Pattern | Status Code | AllowAnonymous | Auth Check Pass |");
        _output.WriteLine("|---|---|---|---|---|");
        foreach (var r in results.OrderBy(x => x.RoutePattern))
        {
            _output.WriteLine($"| {r.Method} | `{r.RoutePattern}` | `{r.StatusCode}` | {r.HasAllowAnonymous} | {(r.StatusCode == 401 ? "✅ 401" : r.HasAllowAnonymous ? "⚠️ AllowAnon" : "❌ UNPROTECTED (" + r.StatusCode + ")")} |");
        }

        // Assert: All non-anonymous endpoints MUST return 401 Unauthorized
        var unprotectedEndpoints = results.Where(r => !r.HasAllowAnonymous && r.StatusCode != (int)HttpStatusCode.Unauthorized).ToList();

        Assert.Empty(unprotectedEndpoints);
    }

    [Fact]
    public async Task PlatformEndpoints_WhenCalledByTenantUser_ShouldReturn403Forbidden()
    {
        // Arrange - la fábrica crea un tenant activo y devuelve el usuario con su TenantId real.
        var (client, user, _) = await AuthenticatedClientFactory.CreateAuthenticatedClientAsync(_factory);
        Assert.NotNull(user.TenantId);

        // Act
        var response = await client.GetAsync("/api/v1/platform/tenants");

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task GetUserNotifications_WhenCalledForAnotherUser_ShouldReturn403Forbidden()
    {
        // Arrange - el tenant del usuario se toma de la tupla devuelta (user.TenantId).
        var (client, user, _) = await AuthenticatedClientFactory.CreateAuthenticatedClientAsync(_factory);
        Assert.NotNull(user.TenantId);
        Guid userBId = Guid.NewGuid();

        // Act - User A tries to read User B's notifications
        var response = await client.GetAsync($"/api/v1/Notifications/user/{userBId}");

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task GetUserNotifications_WhenCalledForSelf_ShouldNotReturnForbiddenOrUnauthorized()
    {
        // Arrange - el tenant del usuario se toma de la tupla devuelta (user.TenantId).
        var (client, userA, _) = await AuthenticatedClientFactory.CreateAuthenticatedClientAsync(_factory);
        Assert.NotNull(userA.TenantId);

        // Act - User A reads their own notifications
        var response = await client.GetAsync($"/api/v1/Notifications/user/{userA.Id}");

        // Assert
        Assert.NotEqual(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.NotEqual(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task HealthLive_WhenCalledWithoutToken_ShouldReturn200Ok()
    {
        // Arrange
        var client = _factory.CreateClient();

        // Act
        var response = await client.GetAsync("/health/live");

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var content = await response.Content.ReadAsStringAsync();
        Assert.Contains("Healthy", content);
    }

    [Fact]
    public async Task HealthReady_WhenCalledWithoutToken_ShouldReturn200Ok()
    {
        // Arrange
        var client = _factory.CreateClient();

        // Act
        var response = await client.GetAsync("/health/ready");

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var content = await response.Content.ReadAsStringAsync();
        Assert.Contains("Healthy", content);
    }

    [Fact]
    public async Task Login_WithSuperAdminCredentials_ShouldReturnRoleNameAndJwtWithRoleClaim()
    {
        // Arrange
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Pos.Infrastructure.Persistence.Context.PosDbContext>();
        var hasher = scope.ServiceProvider.GetRequiredService<Pos.Application.Common.Interfaces.IPasswordHasher>();

        var email = $"super_{Guid.NewGuid():N}@pos.com";
        var password = "SuperPassword123!";
        var user = Pos.Domain.Entities.User.Create(
            new Pos.Domain.ValueObjects.Email(email),
            new Pos.Domain.ValueObjects.PasswordHash(hasher.HashPassword(password)),
            Pos.Domain.Entities.Role.SuperAdminRoleId,
            tenantId: null,
            firstName: "Super",
            lastName: "Admin",
            TimeProvider.System);

        db.Users.Add(user);
        await db.SaveChangesAsync();

        var client = _factory.CreateClient();

        // Act
        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new Pos.Api.Contracts.Requests.LoginRequest(email, password));

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var loginResponse = await response.Content.ReadFromJsonAsync<Pos.Application.Authentication.Commands.Login.LoginResponse>();
        Assert.NotNull(loginResponse);
        Assert.Equal(PlatformRoles.SuperAdmin, loginResponse.Role);
        Assert.Equal(Pos.Domain.Entities.Role.SuperAdminRoleId, loginResponse.RoleId);
        Assert.Null(loginResponse.TenantId);
        Assert.Equal(email, loginResponse.Email);

        var handler = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler();
        var jwt = handler.ReadJwtToken(loginResponse.Token);
        var roleClaim = jwt.Claims.FirstOrDefault(c => c.Type == "role" || c.Type == System.Security.Claims.ClaimTypes.Role);
        Assert.NotNull(roleClaim);
        Assert.Equal(PlatformRoles.SuperAdmin, roleClaim.Value);
    }

    [Fact]
    public async Task Login_WithTenantUserCredentials_ShouldReturnRoleNameAndJwtWithRoleClaim()
    {
        // Arrange
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Pos.Infrastructure.Persistence.Context.PosDbContext>();
        var hasher = scope.ServiceProvider.GetRequiredService<Pos.Application.Common.Interfaces.IPasswordHasher>();

        // Crear y activar el Tenant primero, usar su ID generado para el usuario
        var tenant = Pos.Domain.Entities.Tenant.Create(
            $"Tenant Test {Guid.NewGuid().ToString()[..8]}",
            $"TAX-{Guid.NewGuid().ToString()[..8]}",
            "USD",
            TimeProvider.System);
        tenant.Activate(TimeProvider.System);
        db.Tenants.Add(tenant);
        Guid tenantId = tenant.Id;

        var role = Pos.Domain.Entities.Role.CreateSystemRole(tenantId, TenantRoles.Cajero, null, null, TimeProvider.System);
        db.Roles.Add(role);

        var email = $"cajero_{Guid.NewGuid():N}@tenant.com";
        var password = "CajeroPassword123!";
        var user = Pos.Domain.Entities.User.Create(
            new Pos.Domain.ValueObjects.Email(email),
            new Pos.Domain.ValueObjects.PasswordHash(hasher.HashPassword(password)),
            role.Id,
            tenantId: tenantId,
            firstName: "Carlos",
            lastName: "Operador",
            TimeProvider.System);

        db.Users.Add(user);
        await db.SaveChangesAsync();

        var client = _factory.CreateClient();

        // Act
        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new Pos.Api.Contracts.Requests.LoginRequest(email, password));

        // Assert
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var loginResponse = await response.Content.ReadFromJsonAsync<Pos.Application.Authentication.Commands.Login.LoginResponse>();
        Assert.NotNull(loginResponse);
        Assert.Equal(TenantRoles.Cajero, loginResponse.Role);
        Assert.Equal(role.Id, loginResponse.RoleId);
        Assert.Equal(tenantId, loginResponse.TenantId);
        Assert.Equal(email, loginResponse.Email);

        var handler = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler();
        var jwt = handler.ReadJwtToken(loginResponse.Token);
        var roleClaim = jwt.Claims.FirstOrDefault(c => c.Type == "role" || c.Type == System.Security.Claims.ClaimTypes.Role);
        Assert.NotNull(roleClaim);
        Assert.Equal(TenantRoles.Cajero, roleClaim.Value);
    }
}
