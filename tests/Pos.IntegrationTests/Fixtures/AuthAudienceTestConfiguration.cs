using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Pos.Application.Common.Authentication;
using Pos.Application.Common.Interfaces;
using Pos.Domain.Exceptions;

namespace Pos.IntegrationTests.Fixtures;

/// <summary>
/// Configuración común de audiencias de sesión para las fábricas de pruebas y
/// simulación del navegador: las peticiones a <c>/api/v1/auth/*</c> que no declaren
/// <c>Origin</c> se envían con el origen que usaría el navegador para ese flujo.
/// Los escenarios que prueban explícitamente la ausencia o la audiencia contraria
/// no usan este filtro o envían su propio <c>Origin</c>.
/// </summary>
public static class AuthAudienceTestConfiguration
{
    public const string TenantOrigin = "http://localhost:4200";
    public const string PlatformOrigin = "http://localhost:4201";
    public const string TenantCookieName = "nalunpos_rt";
    public const string PlatformCookieName = "nalunpos_admin_rt";

    /// <summary>
    /// Declara las dos audiencias y completa los orígenes CORS que las sostienen.
    /// El índice 0 de CORS lo siguen fijando las fábricas (o Development); aquí se
    /// añade el origen de plataforma para que ambos sean consistentes.
    /// </summary>
    public static void Apply(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.UseSetting("CorsSettings:AllowedOrigins:1", PlatformOrigin);
        builder.UseSetting("Auth:Audiences:Tenant:CookieName", TenantCookieName);
        builder.UseSetting("Auth:Audiences:Tenant:Origins:0", TenantOrigin);
        builder.UseSetting("Auth:Audiences:Platform:CookieName", PlatformCookieName);
        builder.UseSetting("Auth:Audiences:Platform:Origins:0", PlatformOrigin);
    }

    /// <summary>
    /// Añade el middleware de simulación de <c>Origin</c> del navegador. Las pruebas
    /// nuevas de audiencia usan fábricas propias sin este filtro.
    /// </summary>
    public static void AddDefaultOrigin(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddTransient<IStartupFilter, DefaultAuthOriginStartupFilter>();
    }
}

/// <summary>
/// Inserta el <c>Origin</c> que enviaría el navegador en las peticiones de
/// autenticación que no lo declaren. La elección es la de un cliente real: el login
/// usa el origen de la aplicación del usuario (Admin de plataforma o Web del tenant)
/// y refresh/logout usan la audiencia de la cookie ya emitida.
/// </summary>
public sealed class DefaultAuthOriginStartupFilter : IStartupFilter
{
    private static readonly PathString s_loginPath = new("/api/v1/auth/login");

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
    {
        ArgumentNullException.ThrowIfNull(next);

        return app =>
        {
            app.Use(async (context, nextMiddleware) =>
            {
                if (context.Request.Path.StartsWithSegments("/api/v1/auth") &&
                    !context.Request.Headers.ContainsKey("Origin"))
                {
                    context.Request.Headers["Origin"] = await ResolveOriginAsync(context);
                }

                await nextMiddleware();
            });

            next(app);
        };
    }

    private static async Task<string> ResolveOriginAsync(HttpContext context)
    {
        if (HttpMethods.IsPost(context.Request.Method) &&
            context.Request.Path.Equals(s_loginPath))
        {
            string? email = await TryReadLoginEmailAsync(context.Request);
            if (!string.IsNullOrWhiteSpace(email))
            {
                var lookup = context.RequestServices.GetService<IAuthUserLookup>();
                if (lookup is not null)
                {
                    try
                    {
                        var user = await lookup.FindByEmailAsync(email, context.RequestAborted);
                        if (user is not null &&
                            ClientAudiencePolicy.Allows(ClientAudience.Platform, user.Role, user.User.TenantId))
                        {
                            return AuthAudienceTestConfiguration.PlatformOrigin;
                        }
                    }
                    catch (DomainException)
                    {
                        // Si el formato del correo es inválido (p. ej. prueba de matriz con "x"),
                        // la petición continúa hacia el pipeline normal con la audiencia por defecto.
                    }
                }
            }

            return AuthAudienceTestConfiguration.TenantOrigin;
        }

        // Refresh y logout: la audiencia la determina la cookie que el navegador
        // enviaría desde esa aplicación.
        if (context.Request.Cookies.ContainsKey(AuthAudienceTestConfiguration.PlatformCookieName) &&
            !context.Request.Cookies.ContainsKey(AuthAudienceTestConfiguration.TenantCookieName))
        {
            return AuthAudienceTestConfiguration.PlatformOrigin;
        }

        return AuthAudienceTestConfiguration.TenantOrigin;
    }

    private static async Task<string?> TryReadLoginEmailAsync(HttpRequest request)
    {
        if (request.ContentLength == 0)
        {
            return null;
        }

        request.EnableBuffering();

        try
        {
            using var reader = new StreamReader(request.Body, leaveOpen: true);
            string body = await reader.ReadToEndAsync(request.HttpContext.RequestAborted);
            request.Body.Position = 0;

            if (string.IsNullOrWhiteSpace(body))
            {
                return null;
            }

            using var document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                   document.RootElement.TryGetProperty("email", out var emailElement) &&
                   emailElement.ValueKind == JsonValueKind.String
                ? emailElement.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
