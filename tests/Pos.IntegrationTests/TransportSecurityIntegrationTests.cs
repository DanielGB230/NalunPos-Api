using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.HttpsPolicy;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Pos.Api.Contracts.Requests;
using Pos.IntegrationTests.Fixtures;
using Pos.IntegrationTests.Support;
using Xunit;

namespace Pos.IntegrationTests;

/// <summary>
/// Transporte seguro (F1.I.2 / F1.I.2.b):
///   - HSTS y redirección HTTPS gobernados por <c>Transport:RequireHttps</c> (secure default true),
///     no por el nombre del entorno;
///   - <c>ForwardedHeaders</c> se ejecuta antes de HSTS/redirección (X-Forwarded-Proto se respeta);
///   - la cookie de refresh fuera de Development viaja con Secure + HttpOnly + SameSite=Strict + Path.
/// </summary>
[Collection("IntegrationTests")]
public class TransportSecurityIntegrationTests
{
    private const string RemoteIp = "10.10.10.10";
    private const string PublicHost = "api.nalunpos.test";

    private static WebApplicationFactory<Program> CreateFactory(string environment)
    {
        return CustomWebApplicationFactory.ForEnvironment(environment)
            .WithWebHostBuilder(builder =>
            {
                builder.UseSetting("ForwardedHeaders:KnownProxies:0", RemoteIp);
                builder.ConfigureTestServices(services =>
                {
                    services.AddSingleton<IStartupFilter>(
                        new RemoteIpStartupFilter(IPAddress.Parse(RemoteIp)));
                    services.Configure<HttpsRedirectionOptions>(options => options.HttpsPort = 443);
                });
            });
    }

    private static WebApplicationFactory<Program> CreateFactoryWithDevelopmentSettings()
    {
        // Se usa un host Production para evitar MigrateAsync de Development sobre InMemory.
        // Lo que se prueba es que appsettings.Development.json desactiva el flag y el
        // pipeline lo respeta aunque el nombre del entorno sea Production.
        return CustomWebApplicationFactory.ForEnvironment("Production")
            .WithWebHostBuilder(builder =>
            {
                builder.ConfigureAppConfiguration((_, config) =>
                {
                    config.AddJsonFile(
                        Path.Combine(AppContext.BaseDirectory, "appsettings.Development.json"),
                        optional: false,
                        reloadOnChange: false);
                });
                builder.UseSetting("ForwardedHeaders:KnownProxies:0", RemoteIp);
                builder.ConfigureTestServices(services =>
                {
                    services.AddSingleton<IStartupFilter>(
                        new RemoteIpStartupFilter(IPAddress.Parse(RemoteIp)));
                    services.Configure<HttpsRedirectionOptions>(options => options.HttpsPort = 443);
                });
            });
    }

    private static HttpRequestMessage CreateHealthRequest(string forwardedProto)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        request.Headers.Host = PublicHost;
        request.Headers.Add("X-Forwarded-For", "203.0.113.10");
        request.Headers.Add("X-Forwarded-Proto", forwardedProto);
        return request;
    }

    [Fact]
    public async Task Testing_DoesNotEmitHsts_ForForwardedHttpsRequest()
    {
        using var factory = CreateFactory("Testing");
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        using var request = CreateHealthRequest("https");
        var response = await client.SendAsync(request);

        response.Headers.Contains("Strict-Transport-Security").Should().BeFalse();
    }

    [Fact]
    public async Task Testing_DoesNotRedirectHttpToHttps()
    {
        using var factory = CreateFactory("Testing");
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        using var request = CreateHealthRequest("http");
        var response = await client.SendAsync(request);

        response.StatusCode.Should().NotBe(HttpStatusCode.TemporaryRedirect);
        response.StatusCode.Should().NotBe(HttpStatusCode.PermanentRedirect);
    }

    [Fact]
    public async Task Production_EmitsHsts_ForForwardedHttpsRequest()
    {
        using var factory = CreateFactory("Production");
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        using var request = CreateHealthRequest("https");
        var response = await client.SendAsync(request);

        response.Headers.Contains("Strict-Transport-Security").Should().BeTrue();
    }

    [Fact]
    public async Task Production_RedirectsHttpToHttps()
    {
        using var factory = CreateFactory("Production");
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        using var request = CreateHealthRequest("http");
        var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.TemporaryRedirect);
        response.Headers.Location.Should().NotBeNull();
        response.Headers.Location!.Scheme.Should().Be("https");
    }

    [Theory]
    [InlineData("Staging")]
    [InlineData("Prod")]
    public async Task RequireHttpsDefault_EmitsHsts_OutsideProductionEnvironmentName(string environment)
    {
        using var factory = CreateFactory(environment);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        using var request = CreateHealthRequest("https");
        var response = await client.SendAsync(request);

        response.Headers.Contains("Strict-Transport-Security").Should().BeTrue();
    }

    [Theory]
    [InlineData("Staging")]
    [InlineData("Prod")]
    public async Task RequireHttpsDefault_RedirectsHttpToHttps_OutsideProductionEnvironmentName(string environment)
    {
        using var factory = CreateFactory(environment);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        using var request = CreateHealthRequest("http");
        var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.TemporaryRedirect);
        response.Headers.Location.Should().NotBeNull();
        response.Headers.Location!.Scheme.Should().Be("https");
    }

    [Theory]
    [InlineData("Testing")]
    public async Task RequireHttpsDisabled_DoesNotEmitHsts(string environment)
    {
        using var factory = CreateFactory(environment);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        using var request = CreateHealthRequest("https");
        var response = await client.SendAsync(request);

        response.Headers.Contains("Strict-Transport-Security").Should().BeFalse();
    }

    [Theory]
    [InlineData("Testing")]
    public async Task RequireHttpsDisabled_DoesNotRedirectHttpToHttps(string environment)
    {
        using var factory = CreateFactory(environment);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        using var request = CreateHealthRequest("http");
        var response = await client.SendAsync(request);

        response.StatusCode.Should().NotBe(HttpStatusCode.TemporaryRedirect);
        response.StatusCode.Should().NotBe(HttpStatusCode.PermanentRedirect);
    }

    [Fact]
    public async Task DevelopmentSettings_DisableRequireHttps_SoNoHstsOrRedirect()
    {
        using var factory = CreateFactoryWithDevelopmentSettings();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        using var httpsRequest = CreateHealthRequest("https");
        var httpsResponse = await client.SendAsync(httpsRequest);
        httpsResponse.Headers.Contains("Strict-Transport-Security").Should().BeFalse();

        using var httpRequest = CreateHealthRequest("http");
        var httpResponse = await client.SendAsync(httpRequest);
        httpResponse.StatusCode.Should().NotBe(HttpStatusCode.TemporaryRedirect);
        httpResponse.StatusCode.Should().NotBe(HttpStatusCode.PermanentRedirect);
    }

    [Fact]
    public async Task Login_OutsideDevelopment_EmitsSecureHttpOnlyStrictCookieWithAuthPath()
    {
        using var factory = CustomWebApplicationFactory.ForEnvironment("Testing");
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest("superadmin@test.com", "TestPassword123!"));

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        string setCookie = RefreshTokenCookieAssertions
            .AssertSetCookie(
                response,
                RefreshCookieExpectation.Issued,
                AuthAudienceTestConfiguration.PlatformCookieName)!;

        setCookie.Should().ContainEquivalentOf("secure");
        setCookie.Should().ContainEquivalentOf("httponly");
        setCookie.Should().ContainEquivalentOf("samesite=strict");
        setCookie.Should().ContainEquivalentOf("path=/api/v1/auth");
    }
}
