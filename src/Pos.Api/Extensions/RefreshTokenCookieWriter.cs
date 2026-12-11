using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Pos.Api.Options;
using Pos.Application.Common.Authentication;
using Pos.Domain.Common;

namespace Pos.Api.Extensions;

/// <summary>
/// Escritor de las cookies HttpOnly de refresh token, una por audiencia
/// (<see cref="AuthAudiencesOptions"/>). Atributos:
///   - HttpOnly: no accesible desde JavaScript (mitiga XSS).
///   - SameSite=Strict: no se envía en peticiones cross-site (mitiga CSRF).
///   - Path=/api/v1/auth: acotada solo a los endpoints de autenticación.
///   - Secure=true fuera de Development; en Development sigue la petición (HTTP permitido).
///   - Max-Age: vigencia efectiva del refresh token emitido.
/// </summary>
public class RefreshTokenCookieWriter
{
    private readonly AuthAudiencesOptions _audiences;
    private readonly IHostEnvironment _env;

    /// <summary>Ruta de la cookie (acotada a los endpoints de autenticación).</summary>
    public const string CookiePath = "/api/v1/auth";

    public RefreshTokenCookieWriter(AuthAudiencesOptions audiences, IHostEnvironment env)
    {
        _audiences = audiences ?? throw new ArgumentNullException(nameof(audiences));
        _env = env ?? throw new ArgumentNullException(nameof(env));
    }

    /// <summary>Nombre de la cookie de refresh token de la audiencia indicada.</summary>
    public string CookieNameFor(ClientAudience audience) => _audiences.For(audience).CookieName;

    /// <summary>Escribe la cookie de la audiencia con el refresh token y su vigencia.</summary>
    public void Write(HttpResponse response, ClientAudience audience, string token, int maxAgeSeconds)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentException.ThrowIfNullOrWhiteSpace(token);

        var cookieOptions = new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Strict,
            Path = CookiePath,
            MaxAge = TimeSpan.FromSeconds(maxAgeSeconds),
            Secure = !_env.IsDevelopment()
        };

        response.Cookies.Append(CookieNameFor(audience), token, cookieOptions);
    }

    /// <summary>
    /// Borra la cookie de la audiencia solo si la sesión murió definitivamente según
    /// la política (ADR 0032).
    /// </summary>
    public void ClearIfSessionEnded(HttpResponse response, ClientAudience audience, DomainError error)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(error);

        if (RefreshTokenCookiePolicy.ShouldClear(error))
        {
            Clear(response, audience);
        }
    }

    /// <summary>
    /// Borra siempre la cookie de la audiencia (logout idempotente, ADR 0032).
    /// </summary>
    public void ClearOnLogout(HttpResponse response, ClientAudience audience)
    {
        ArgumentNullException.ThrowIfNull(response);
        Clear(response, audience);
    }

    /// <summary>
    /// Borra la cookie de refresh token de la audiencia (expiración inmediata).
    /// Privado: solo se accede a través de las operaciones gobernadas por la política.
    /// </summary>
    private void Clear(HttpResponse response, ClientAudience audience)
    {
        var cookieOptions = new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Strict,
            Path = CookiePath,
            MaxAge = TimeSpan.Zero
        };

        response.Cookies.Append(CookieNameFor(audience), string.Empty, cookieOptions);
    }
}
