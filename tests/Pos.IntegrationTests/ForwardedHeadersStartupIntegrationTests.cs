using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Pos.IntegrationTests.Fixtures;
using Pos.IntegrationTests.Support;
using Xunit;

namespace Pos.IntegrationTests;

/// <summary>
/// Validación al arranque de la configuración de <c>ForwardedHeaders</c> (F1.I.2):
/// las entradas mal formadas abortan el host y, en Production sin proxies/redes
/// conocidas, se emite una advertencia explícita (fail-closed en runtime, aviso en arranque).
/// </summary>
[Collection("IntegrationTests")]
public class ForwardedHeadersStartupIntegrationTests
{
    private static WebApplicationFactory<Program> CreateFactory(
        string environment,
        Action<IWebHostBuilder>? configure = null)
    {
        return CustomWebApplicationFactory.ForEnvironment(environment)
            .WithWebHostBuilder(builder =>
            {
                configure?.Invoke(builder);
            });
    }

    [Fact]
    public void App_FailsToStart_WhenKnownProxyIsNotAnIpAddress()
    {
        using var factory = CreateFactory("Testing", builder =>
            builder.UseSetting("ForwardedHeaders:KnownProxies:0", "not-an-ip"));

        Action act = () => _ = factory.CreateClient();

        act.Should().Throw<Exception>()
            .Where(ex => ex.ToString().Contains("ForwardedHeaders:KnownProxies") &&
                         ex.ToString().Contains("not-an-ip"));
    }

    [Fact]
    public void App_FailsToStart_WhenKnownNetworkIsNotAValidCidr()
    {
        using var factory = CreateFactory("Testing", builder =>
            builder.UseSetting("ForwardedHeaders:KnownNetworks:0", "10.0.0.0/99"));

        Action act = () => _ = factory.CreateClient();

        act.Should().Throw<Exception>()
            .Where(ex => ex.ToString().Contains("ForwardedHeaders:KnownNetworks") &&
                         ex.ToString().Contains("10.0.0.0/99"));
    }

    [Fact]
    public void App_FailsToStart_WhenForwardLimitIsLessThanOne()
    {
        using var factory = CreateFactory("Testing", builder =>
            builder.UseSetting("ForwardedHeaders:ForwardLimit", "0"));

        Action act = () => _ = factory.CreateClient();

        act.Should().Throw<Exception>()
            .Where(ex => ex.ToString().Contains("ForwardedHeaders:ForwardLimit"));
    }

    [Fact]
    public void Production_LogsWarning_WhenNoKnownProxiesOrNetworksAreConfigured()
    {
        var provider = new CapturingLoggerProvider();

        using var factory = CreateFactory("Production", builder =>
            builder.ConfigureTestServices(services =>
                services.AddSingleton<ILoggerProvider>(provider)));

        _ = factory.CreateClient();

        var warnings = provider.Entries
            .Where(entry =>
                entry.Level == LogLevel.Warning &&
                entry.Category.Contains("ForwardedHeaders", StringComparison.Ordinal))
            .ToList();

        warnings.Should().ContainSingle();
        warnings[0].Message.Should()
            .Contain("KnownProxies")
            .And.Contain("KnownNetworks");
    }

    [Fact]
    public void Production_DoesNotLogForwardedHeadersWarning_WhenKnownProxiesAreConfigured()
    {
        var provider = new CapturingLoggerProvider();

        using var factory = CreateFactory("Production", builder =>
        {
            builder.UseSetting("ForwardedHeaders:KnownProxies:0", "10.0.0.1");
            builder.ConfigureTestServices(services =>
                services.AddSingleton<ILoggerProvider>(provider));
        });

        _ = factory.CreateClient();

        provider.Entries.Should().NotContain(entry =>
            entry.Level == LogLevel.Warning &&
            entry.Category.Contains("ForwardedHeaders", StringComparison.Ordinal));
    }

    [Fact]
    public void Testing_DoesNotLogForwardedHeadersWarning_WhenNoKnownProxiesOrNetworksAreConfigured()
    {
        var provider = new CapturingLoggerProvider();

        using var factory = CreateFactory("Testing", builder =>
            builder.ConfigureTestServices(services =>
                services.AddSingleton<ILoggerProvider>(provider)));

        _ = factory.CreateClient();

        provider.Entries.Should().NotContain(entry =>
            entry.Level == LogLevel.Warning &&
            entry.Category.Contains("ForwardedHeaders", StringComparison.Ordinal));
    }
}
