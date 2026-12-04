using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Pos.Api.Contracts.Requests;
using Pos.Application.Common.Interfaces;
using Pos.Domain.ValueObjects;
using Pos.Infrastructure.Authentication;
using Pos.IntegrationTests.Fixtures;
using Xunit;

namespace Pos.IntegrationTests;

/// <summary>
/// Contrato HTTP cuando la verificación de contraseña falla por infraestructura (no por
/// formato del hash): la excepción debe propagarse y el pipeline debe responder 500
/// ProblemDetails genérico, sin filtrar el mensaje ni el stack (F1.I.2.d).
/// </summary>
[Collection("IntegrationTests")]
public class AuthLoginHasherFailureHttpIntegrationTests
{
    private const string InfrastructureFailurePassword = "SimulatedInfrastructureFailure123!";

    [Fact]
    public async Task Login_WhenPasswordHasherThrowsInfrastructureException_Returns500ProblemDetailsWithoutLeakingDetails()
    {
        using var factory = new CustomWebApplicationFactory()
            .WithWebHostBuilder(builder =>
            {
                builder.ConfigureTestServices(services =>
                {
                    services.RemoveAll<IPasswordHasher>();
                    services.AddSingleton<IPasswordHasher, InfrastructureFailingPasswordHasher>();
                });
            });
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        using var response = await client.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest("superadmin@test.com", InfrastructureFailurePassword));

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        string body = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(body);
        Assert.Equal(500, document.RootElement.GetProperty("status").GetInt32());
        Assert.Contains("error inesperado", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("fallo simulado", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("OutOfMemory", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("at Pos.", body, StringComparison.Ordinal);
    }

    private sealed class InfrastructureFailingPasswordHasher : IPasswordHasher
    {
        private readonly PasswordHasher _inner = new();

        public string HashPassword(string password) => _inner.HashPassword(password);

        public bool VerifyPassword(string password, string passwordHash)
        {
            ThrowIfMarker(password);
            return _inner.VerifyPassword(password, passwordHash);
        }

        public bool Verify(string password, PasswordHash passwordHash)
        {
            ThrowIfMarker(password);
            return _inner.Verify(password, passwordHash);
        }

        public bool NeedsRehash(PasswordHash passwordHash) => _inner.NeedsRehash(passwordHash);

        private static void ThrowIfMarker(string password)
        {
            if (password == InfrastructureFailurePassword)
            {
                throw new SimulatedInfrastructureException("fallo simulado de derivación");
            }
        }
    }

    /// <summary>Falla de infraestructura simulada (no reservada por el runtime).</summary>
    private sealed class SimulatedInfrastructureException : Exception
    {
        public SimulatedInfrastructureException()
        {
        }

        public SimulatedInfrastructureException(string message)
            : base(message)
        {
        }

        public SimulatedInfrastructureException(string message, Exception innerException)
            : base(message, innerException)
        {
        }
    }
}
