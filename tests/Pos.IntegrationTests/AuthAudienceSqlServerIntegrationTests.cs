using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pos.Api.Contracts.Requests;
using Pos.Application.Authentication;
using Pos.Application.Authentication.Commands.Login;
using Pos.Application.Common.Authorization;
using Pos.Application.Common.Interfaces;
using Pos.Domain.Authentication;
using Pos.Domain.Common;
using Pos.Domain.Entities;
using Pos.Domain.ValueObjects;
using Pos.IntegrationTests.Fixtures;
using Pos.IntegrationTests.Support;
using Xunit;

namespace Pos.IntegrationTests;

/// <summary>
/// F1.J.1 contra SQL Server real: la audiencia se deriva exclusivamente de Origin,
/// cada aplicación tiene su propia cookie y una sesión no puede cruzar de audiencia.
/// Esta fábrica NO simula Origin para que cada petición declare explícitamente el suyo.
/// </summary>
[Collection("IntegrationTests")]
public class AuthAudienceSqlServerIntegrationTests : IAsyncLifetime, IDisposable
{
    private const string SuperAdminPassword = "SuperAudiencePass123!";
    private const string TenantPassword = "TenantAudiencePass123!";
    private const string UnknownOrigin = "http://localhost:4300";
    private const string TenantCookieName = AuthAudienceTestConfiguration.TenantCookieName;
    private const string PlatformCookieName = AuthAudienceTestConfiguration.PlatformCookieName;

    private static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly MsSqlTestFixture _fixture;
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;
    private int _ipCounter;

    public AuthAudienceSqlServerIntegrationTests(MsSqlTestFixture fixture)
    {
        _fixture = fixture;
    }

    public Task InitializeAsync()
    {
        _factory = new MsSqlWebApplicationFactory(_fixture.ConnectionString, addDefaultOrigin: false);
        _client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = false
        });
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    public void Dispose()
    {
        _client?.Dispose();
        _factory?.Dispose();
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task LoginRefreshAndLogout_UseOnlyTheAudienceResolvedFromOrigin()
    {
        // Origin ausente o desconocido: fail-closed antes de ejecutar el caso de uso.
        await AssertAudienceUnresolvedAsync(await SendAsync(
            "/api/v1/auth/login",
            body: new LoginRequest("nobody@test.com", "WrongPassword123!")));
        await AssertAudienceUnresolvedAsync(await SendAsync(
            "/api/v1/auth/refresh",
            origin: UnknownOrigin));
        await AssertAudienceUnresolvedAsync(await SendAsync(
            "/api/v1/auth/logout"));

        SeededSuperAdmin superAdmin = await SeedSuperAdminAsync();

        // SuperAdmin no puede crear una sesión desde la Web del tenant.
        HttpResponseMessage mismatch = await SendAsync(
            "/api/v1/auth/login",
            AuthAudienceTestConfiguration.TenantOrigin,
            body: new LoginRequest(superAdmin.Email, superAdmin.Password));
        await AssertProblemCodeAsync(mismatch, HttpStatusCode.Forbidden, AuthAudienceErrors.MismatchCode);
        AssertNoCookies(mismatch);
        await using (var db = _fixture.CreateDbContext(isSuperAdmin: true))
        {
            Assert.Equal(0, await db.RefreshTokens.CountAsync(t => t.UserId == superAdmin.UserId));
        }

        // La audiencia Platform emite exclusivamente su propia cookie.
        HttpResponseMessage platformLogin = await SendAsync(
            "/api/v1/auth/login",
            AuthAudienceTestConfiguration.PlatformOrigin,
            body: new LoginRequest(superAdmin.Email, superAdmin.Password));
        Assert.Equal(HttpStatusCode.OK, platformLogin.StatusCode);
        string platformToken = ReadIssuedCookie(platformLogin, PlatformCookieName);
        RefreshTokenCookieAssertions.AssertSetCookie(platformLogin, RefreshCookieExpectation.Absent, TenantCookieName);
        var platformPayload = await platformLogin.Content.ReadFromJsonAsync<LoginResponse>(s_jsonOptions);
        Assert.NotNull(platformPayload);

        string adminEmail = await ProvisionActiveTenantAdminAsync(platformPayload.Token);

        // Un rol de tenant solo entra por la Web del tenant.
        HttpResponseMessage tenantPlatformMismatch = await SendAsync(
            "/api/v1/auth/login",
            AuthAudienceTestConfiguration.PlatformOrigin,
            body: new LoginRequest(adminEmail, TenantPassword));
        await AssertProblemCodeAsync(tenantPlatformMismatch, HttpStatusCode.Forbidden, AuthAudienceErrors.MismatchCode);
        AssertNoCookies(tenantPlatformMismatch);

        HttpResponseMessage tenantLogin = await SendAsync(
            "/api/v1/auth/login",
            AuthAudienceTestConfiguration.TenantOrigin,
            body: new LoginRequest(adminEmail, TenantPassword));
        Assert.Equal(HttpStatusCode.OK, tenantLogin.StatusCode);
        string tenantToken = ReadIssuedCookie(tenantLogin, TenantCookieName);
        RefreshTokenCookieAssertions.AssertSetCookie(tenantLogin, RefreshCookieExpectation.Absent, PlatformCookieName);

        // Un login fallido conserva la cookie válida ya existente de esa audiencia.
        string tenantCookie = Cookie(TenantCookieName, tenantToken);
        HttpResponseMessage failedLogin = await SendAsync(
            "/api/v1/auth/login",
            AuthAudienceTestConfiguration.TenantOrigin,
            tenantCookie,
            new LoginRequest(adminEmail, "WrongPassword123!"));
        Assert.Equal(HttpStatusCode.Unauthorized, failedLogin.StatusCode);
        AssertNoCookies(failedLogin);

        // Logout de Platform borra solo nalunpos_admin_rt, aunque viajen ambas cookies.
        HttpResponseMessage platformLogout = await SendAsync(
            "/api/v1/auth/logout",
            AuthAudienceTestConfiguration.PlatformOrigin,
            $"{Cookie(PlatformCookieName, platformToken)}; {tenantCookie}");
        Assert.Equal(HttpStatusCode.NoContent, platformLogout.StatusCode);
        RefreshTokenCookieAssertions.AssertSetCookie(platformLogout, RefreshCookieExpectation.Cleared, PlatformCookieName);
        RefreshTokenCookieAssertions.AssertSetCookie(platformLogout, RefreshCookieExpectation.Absent, TenantCookieName);

        // La sesión Tenant sigue viva y rota normalmente con el mismo token original.
        HttpResponseMessage tenantRefresh = await SendAsync(
            "/api/v1/auth/refresh",
            AuthAudienceTestConfiguration.TenantOrigin,
            tenantCookie);
        Assert.Equal(HttpStatusCode.OK, tenantRefresh.StatusCode);
        _ = ReadIssuedCookie(tenantRefresh, TenantCookieName);
        RefreshTokenCookieAssertions.AssertSetCookie(tenantRefresh, RefreshCookieExpectation.Absent, PlatformCookieName);
    }

    [Fact]
    public async Task Refresh_WithAnotherAudiencesCookie_DoesNotRestoreOrConsumeTheSession()
    {
        AudienceSessions sessions = await CreateAudienceSessionsAsync();

        // La cookie Platform no se lee en una petición con Origin Tenant.
        HttpResponseMessage platformCookieOnTenant = await SendAsync(
            "/api/v1/auth/refresh",
            AuthAudienceTestConfiguration.TenantOrigin,
            Cookie(PlatformCookieName, sessions.PlatformToken));
        await AssertProblemCodeAsync(platformCookieOnTenant, HttpStatusCode.Unauthorized, "Auth.RefreshTokenInvalid");
        RefreshTokenCookieAssertions.AssertSetCookie(platformCookieOnTenant, RefreshCookieExpectation.Cleared, TenantCookieName);
        RefreshTokenCookieAssertions.AssertSetCookie(platformCookieOnTenant, RefreshCookieExpectation.Absent, PlatformCookieName);

        // La familia Platform quedó intacta: el mismo token rota en su audiencia.
        HttpResponseMessage validPlatformRefresh = await SendAsync(
            "/api/v1/auth/refresh",
            AuthAudienceTestConfiguration.PlatformOrigin,
            Cookie(PlatformCookieName, sessions.PlatformToken));
        Assert.Equal(HttpStatusCode.OK, validPlatformRefresh.StatusCode);
        string platformToken = ReadIssuedCookie(validPlatformRefresh, PlatformCookieName);

        // Viceversa: la cookie Tenant no se lee con Origin Platform.
        HttpResponseMessage tenantCookieOnPlatform = await SendAsync(
            "/api/v1/auth/refresh",
            AuthAudienceTestConfiguration.PlatformOrigin,
            Cookie(TenantCookieName, sessions.TenantToken));
        await AssertProblemCodeAsync(tenantCookieOnPlatform, HttpStatusCode.Unauthorized, "Auth.RefreshTokenInvalid");
        RefreshTokenCookieAssertions.AssertSetCookie(tenantCookieOnPlatform, RefreshCookieExpectation.Cleared, PlatformCookieName);
        RefreshTokenCookieAssertions.AssertSetCookie(tenantCookieOnPlatform, RefreshCookieExpectation.Absent, TenantCookieName);

        HttpResponseMessage validTenantRefresh = await SendAsync(
            "/api/v1/auth/refresh",
            AuthAudienceTestConfiguration.TenantOrigin,
            Cookie(TenantCookieName, sessions.TenantToken));
        Assert.Equal(HttpStatusCode.OK, validTenantRefresh.StatusCode);
        string tenantToken = ReadIssuedCookie(validTenantRefresh, TenantCookieName);

        // Incluso si un token válido se coloca bajo el nombre de la otra cookie, el
        // usuario no coincide con la audiencia: 403, sin borrarla ni consumirlo.
        HttpResponseMessage platformUserOnTenant = await SendAsync(
            "/api/v1/auth/refresh",
            AuthAudienceTestConfiguration.TenantOrigin,
            Cookie(TenantCookieName, platformToken));
        await AssertProblemCodeAsync(platformUserOnTenant, HttpStatusCode.Forbidden, AuthAudienceErrors.MismatchCode);
        AssertNoCookies(platformUserOnTenant);

        HttpResponseMessage platformStillValid = await SendAsync(
            "/api/v1/auth/refresh",
            AuthAudienceTestConfiguration.PlatformOrigin,
            Cookie(PlatformCookieName, platformToken));
        Assert.Equal(HttpStatusCode.OK, platformStillValid.StatusCode);

        HttpResponseMessage tenantUserOnPlatform = await SendAsync(
            "/api/v1/auth/refresh",
            AuthAudienceTestConfiguration.PlatformOrigin,
            Cookie(PlatformCookieName, tenantToken));
        await AssertProblemCodeAsync(tenantUserOnPlatform, HttpStatusCode.Forbidden, AuthAudienceErrors.MismatchCode);
        AssertNoCookies(tenantUserOnPlatform);

        HttpResponseMessage tenantStillValid = await SendAsync(
            "/api/v1/auth/refresh",
            AuthAudienceTestConfiguration.TenantOrigin,
            Cookie(TenantCookieName, tenantToken));
        Assert.Equal(HttpStatusCode.OK, tenantStillValid.StatusCode);
    }

    private async Task<AudienceSessions> CreateAudienceSessionsAsync()
    {
        SeededSuperAdmin superAdmin = await SeedSuperAdminAsync();
        HttpResponseMessage platformLogin = await SendAsync(
            "/api/v1/auth/login",
            AuthAudienceTestConfiguration.PlatformOrigin,
            body: new LoginRequest(superAdmin.Email, superAdmin.Password));
        Assert.Equal(HttpStatusCode.OK, platformLogin.StatusCode);
        string platformToken = ReadIssuedCookie(platformLogin, PlatformCookieName);
        var platformPayload = await platformLogin.Content.ReadFromJsonAsync<LoginResponse>(s_jsonOptions);
        Assert.NotNull(platformPayload);

        string adminEmail = await ProvisionActiveTenantAdminAsync(platformPayload.Token);
        HttpResponseMessage tenantLogin = await SendAsync(
            "/api/v1/auth/login",
            AuthAudienceTestConfiguration.TenantOrigin,
            body: new LoginRequest(adminEmail, TenantPassword));
        Assert.Equal(HttpStatusCode.OK, tenantLogin.StatusCode);

        return new AudienceSessions(platformToken, ReadIssuedCookie(tenantLogin, TenantCookieName));
    }

    private async Task<SeededSuperAdmin> SeedSuperAdminAsync()
    {
        string unique = Guid.NewGuid().ToString("N")[..10];
        string email = $"sa_audience_{unique}@platform.test";

        await using var db = _fixture.CreateDbContext(tenantId: null, isSuperAdmin: true);
        using var scope = _factory.Services.CreateScope();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();

        var superRole = await db.Roles.IgnoreQueryFilters()
            .FirstOrDefaultAsync(r => r.Id == Role.SuperAdminRoleId);
        if (superRole is null)
        {
            superRole = Role.CreatePlatformRole(
                Role.SuperAdminRoleId,
                PlatformScope.TenantId,
                PlatformRoles.SuperAdmin,
                "Administrador Global",
                SuperAdminRoleCatalog.Permissions,
                TimeProvider.System);
            db.Roles.Add(superRole);
        }
        else
        {
            superRole.SyncSystemPermissions(SuperAdminRoleCatalog.Permissions);
        }

        var user = User.Create(
            new Email(email),
            new PasswordHash(hasher.HashPassword(SuperAdminPassword)),
            Role.SuperAdminRoleId,
            tenantId: null,
            "Super",
            "Audience",
            TimeProvider.System);
        db.Users.Add(user);
        await db.SaveChangesAsync();

        return new SeededSuperAdmin(user.Id, email, SuperAdminPassword);
    }

    private async Task<string> ProvisionActiveTenantAdminAsync(string superAdminAccessToken)
    {
        string unique = Guid.NewGuid().ToString("N")[..10];
        string adminEmail = $"tadmin_audience_{unique}@empresa.test";

        HttpResponseMessage createResponse = await SendAsync(
            "/api/v1/platform/tenants",
            body: new CreateTenantRequest(
                $"Empresa Audience {unique}",
                $"TAX-AUDIENCE-{unique}",
                "USD",
                adminEmail,
                TenantPassword),
            bearerToken: superAdminAccessToken);
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
        Guid tenantId = await createResponse.Content.ReadFromJsonAsync<Guid>();

        HttpResponseMessage activateResponse = await SendAsync(
            $"/api/v1/platform/tenants/{tenantId}/status",
            method: HttpMethod.Patch,
            body: new ChangeStatusRequest(true),
            bearerToken: superAdminAccessToken);
        Assert.Equal(HttpStatusCode.OK, activateResponse.StatusCode);

        return adminEmail;
    }

    private async Task<HttpResponseMessage> SendAsync(
        string path,
        string? origin = null,
        string? cookie = null,
        object? body = null,
        string? bearerToken = null,
        HttpMethod? method = null)
    {
        using var request = new HttpRequestMessage(method ?? HttpMethod.Post, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (origin is not null)
        {
            request.Headers.TryAddWithoutValidation("Origin", origin);
        }

        if (cookie is not null)
        {
            request.Headers.TryAddWithoutValidation("Cookie", cookie);
        }

        if (bearerToken is not null)
        {
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", bearerToken);
        }

        int ip = Interlocked.Increment(ref _ipCounter);
        request.Headers.TryAddWithoutValidation("X-Forwarded-For", $"10.210.{(ip >> 8) & 0xFF}.{ip & 0xFF}");
        return await _client.SendAsync(request);
    }

    private static async Task AssertAudienceUnresolvedAsync(HttpResponseMessage response)
    {
        await AssertProblemCodeAsync(response, HttpStatusCode.BadRequest, AuthAudienceErrors.UnresolvedCode);
        AssertNoCookies(response);
    }

    private static async Task AssertProblemCodeAsync(
        HttpResponseMessage response,
        HttpStatusCode expectedStatus,
        string expectedCode)
    {
        Assert.Equal(expectedStatus, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(expectedCode, problem.RootElement.GetProperty("code").GetString());
    }

    private static void AssertNoCookies(HttpResponseMessage response)
    {
        RefreshTokenCookieAssertions.AssertSetCookie(response, RefreshCookieExpectation.Absent, TenantCookieName);
        RefreshTokenCookieAssertions.AssertSetCookie(response, RefreshCookieExpectation.Absent, PlatformCookieName);
    }

    private static string ReadIssuedCookie(HttpResponseMessage response, string cookieName)
    {
        string setCookie = RefreshTokenCookieAssertions.AssertSetCookie(
            response,
            RefreshCookieExpectation.Issued,
            cookieName)!;
        return setCookie.Split(';')[0][(cookieName.Length + 1)..];
    }

    private static string Cookie(string name, string value) => $"{name}={value}";

    private sealed record SeededSuperAdmin(Guid UserId, string Email, string Password);

    private sealed record AudienceSessions(string PlatformToken, string TenantToken);
}
