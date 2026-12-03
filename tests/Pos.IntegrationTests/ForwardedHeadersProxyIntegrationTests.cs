using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Pos.IntegrationTests.Fixtures;
using Pos.IntegrationTests.Support;
using Xunit;

namespace Pos.IntegrationTests;

/// <summary>
/// Orden y efecto real de <c>UseForwardedHeaders</c> (F1.I.2):
///   - con un proxy conocido, <c>AuthPolicy</c> particiona por la IP del cliente;
///   - con un proxy desconocido, <c>X-Forwarded-For</c> se ignora (anti-spoofing).
/// </summary>
[Collection("IntegrationTests")]
public class ForwardedHeadersProxyIntegrationTests
{
    private const string RemoteIp = "10.10.10.10";
    private const string UnknownProxyIp = "10.10.10.99";

    private static WebApplicationFactory<Program> CreateFactory(string knownProxyIp)
    {
        return CustomWebApplicationFactory.ForEnvironment("Testing")
            .WithWebHostBuilder(builder =>
            {
                builder.UseSetting("ForwardedHeaders:KnownProxies:0", knownProxyIp);
                builder.ConfigureTestServices(services =>
                    services.AddSingleton<IStartupFilter>(
                        new RemoteIpStartupFilter(IPAddress.Parse(RemoteIp))));
            });
    }

    private static HttpRequestMessage CreateLoginRequest(string forwardedFor)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
        {
            Content = JsonContent.Create(new
            {
                email = "nobody@test.com",
                password = "InvalidPassword123!"
            })
        };
        request.Headers.Add("X-Forwarded-For", forwardedFor);
        return request;
    }

    [Fact]
    public async Task KnownProxy_PartitionsAuthPolicyByForwardedClientIp()
    {
        using var factory = CreateFactory(knownProxyIp: RemoteIp);
        using var client = factory.CreateClient();

        for (int attempt = 0; attempt < CustomWebApplicationFactory.AuthPolicyPermitLimit; attempt++)
        {
            using var request = CreateLoginRequest("203.0.113.10");
            var response = await client.SendAsync(request);
            response.StatusCode.Should().NotBe(HttpStatusCode.TooManyRequests);
        }

        using var sixthFromClientA = CreateLoginRequest("203.0.113.10");
        var sixthFromClientAResponse = await client.SendAsync(sixthFromClientA);
        sixthFromClientAResponse.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);

        using var firstFromClientB = CreateLoginRequest("203.0.113.11");
        var firstFromClientBResponse = await client.SendAsync(firstFromClientB);
        firstFromClientBResponse.StatusCode.Should().NotBe(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task UnknownProxy_IgnoresForwardedFor_SoSpoofedClientIpsShareProxyPartition()
    {
        using var factory = CreateFactory(knownProxyIp: UnknownProxyIp);
        using var client = factory.CreateClient();

        for (int attempt = 0; attempt < CustomWebApplicationFactory.AuthPolicyPermitLimit; attempt++)
        {
            using var request = CreateLoginRequest($"203.0.113.{attempt + 10}");
            var response = await client.SendAsync(request);
            response.StatusCode.Should().NotBe(HttpStatusCode.TooManyRequests);
        }

        using var sixthWithYetAnotherSpoofedIp = CreateLoginRequest("203.0.113.99");
        var sixthResponse = await client.SendAsync(sixthWithYetAnotherSpoofedIp);
        sixthResponse.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
    }
}
