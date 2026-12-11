using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.HttpsPolicy;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Pos.Api.Contracts.Requests;
using Pos.IntegrationTests.Fixtures;
using Pos.IntegrationTests.Support;

namespace Pos.IntegrationTests;

/// <summary>
/// Transporte seguro sobre TLS real (F1.J.0).
/// </summary>
/// <remarks>
/// A diferencia de <see cref="TransportSecurityIntegrationTests"/>, que usa el TestServer en
/// memoria, esta prueba arranca Kestrel en proceso con un certificado efímero autofirmado.
/// No usa <c>dotnet dev-certs</c>, no toca la red y no depende de un proxy: sobre una petición
/// HTTPS real, la cookie de la audiencia Platform se emite con <c>Secure</c>, y HSTS y la redirección
/// HTTP→HTTPS operan en el pipeline.
/// </remarks>
[Collection("IntegrationTests")]
public class TransportSecurityKestrelHttpsIntegrationTests
{
    private const string PublicHost = "api.nalunpos.test";

    [Fact]
    public async Task HttpsKestrel_EmitsSecureCookieAndHsts_AndRedirectsHttpToHttps()
    {
        int httpPort = GetFreeTcpPort();
        int httpsPort = GetFreeTcpPort();

        using var certificate = CreateEphemeralCertificate();

        using var factory = CustomWebApplicationFactory.ForEnvironment("Production")
            .WithWebHostBuilder(builder =>
            {
                builder.UseSetting("Transport:RequireHttps", "true");
                builder.ConfigureTestServices(services =>
                {
                    services.Configure<HttpsRedirectionOptions>(options => options.HttpsPort = httpsPort);
                });
            });

        factory.UseKestrel(options =>
        {
            options.ListenLocalhost(httpPort);
            options.ListenLocalhost(httpsPort, listen => listen.UseHttps(certificate));
        });
        factory.StartServer();

        using var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            ServerCertificateCustomValidationCallback = (_, serverCertificate, _, _) =>
                serverCertificate is not null &&
                string.Equals(serverCertificate.Thumbprint, certificate.Thumbprint, StringComparison.OrdinalIgnoreCase)
        };

        using var httpsClient = new HttpClient(handler)
        {
            BaseAddress = new Uri($"https://localhost:{httpsPort}")
        };

        // 1. HTTPS real: HSTS presente y cookie Secure/HttpOnly/SameSite=Strict/Path.
        using var loginRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
        {
            Content = JsonContent.Create(new LoginRequest("superadmin@test.com", "TestPassword123!"))
        };
        loginRequest.Headers.Host = PublicHost;

        using var loginResponse = await httpsClient.SendAsync(loginRequest);

        loginResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        loginResponse.Headers.Contains("Strict-Transport-Security").Should().BeTrue(
            "la respuesta viaja por HTTPS real y el host público no está excluido de HSTS");

        string setCookie = RefreshTokenCookieAssertions
            .AssertSetCookie(
                loginResponse,
                RefreshCookieExpectation.Issued,
                AuthAudienceTestConfiguration.PlatformCookieName)!;
        setCookie.Should().ContainEquivalentOf("secure");
        setCookie.Should().ContainEquivalentOf("httponly");
        setCookie.Should().ContainEquivalentOf("samesite=strict");
        setCookie.Should().ContainEquivalentOf("path=/api/v1/auth");

        // 2. HTTP real: la redirección a HTTPS se ejecuta antes de los endpoints.
        using var httpClient = new HttpClient(handler)
        {
            BaseAddress = new Uri($"http://localhost:{httpPort}")
        };
        using var redirectRequest = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        redirectRequest.Headers.Host = PublicHost;

        using var redirectResponse = await httpClient.SendAsync(redirectRequest);

        redirectResponse.StatusCode.Should().Be(HttpStatusCode.TemporaryRedirect);
        redirectResponse.Headers.Location.Should().NotBeNull();
        redirectResponse.Headers.Location!.Scheme.Should().Be("https");
        redirectResponse.Headers.Location.Host.Should().Be(PublicHost);
        redirectResponse.Headers.Location.Port.Should().Be(httpsPort);
    }

    private static int GetFreeTcpPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }

    private static X509Certificate2 CreateEphemeralCertificate()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(
            "CN=localhost",
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);

        request.CertificateExtensions.Add(
            new X509BasicConstraintsExtension(certificateAuthority: false, hasPathLengthConstraint: false, 0, critical: false));
        request.CertificateExtensions.Add(
            new X509KeyUsageExtension(
                X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment,
                critical: false));
        request.CertificateExtensions.Add(
            new X509EnhancedKeyUsageExtension(
                new OidCollection { new("1.3.6.1.5.5.7.3.1") },
                critical: false));

        var subjectAlternativeNames = new SubjectAlternativeNameBuilder();
        subjectAlternativeNames.AddDnsName("localhost");
        subjectAlternativeNames.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(subjectAlternativeNames.Build());

        using var selfSigned = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddMinutes(-5),
            DateTimeOffset.UtcNow.AddHours(1));

        // Exportar/importar PFX garantiza que la clave privada sea utilizable por Kestrel
        // en Windows (CreateSelfSigned puede devolver una clave efímera no exportable).
        return X509CertificateLoader.LoadPkcs12(selfSigned.Export(X509ContentType.Pfx), password: null);
    }
}
