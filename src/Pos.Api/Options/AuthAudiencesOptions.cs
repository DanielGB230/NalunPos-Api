using Pos.Application.Common.Authentication;

namespace Pos.Api.Options;

/// <summary>
/// Audiencias de sesión configuradas (<c>Auth:Audiences</c>). Cada audiencia define
/// los orígenes que la representan y el nombre de su cookie de refresh token.
/// La resolución es fail-closed: un origen no listado no pertenece a ninguna audiencia.
/// </summary>
public sealed class AuthAudiencesOptions
{
    /// <summary>Clave de configuración de la sección.</summary>
    public const string SectionName = "Auth:Audiences";

    /// <summary>Audiencia del Admin de plataforma.</summary>
    public AudienceSettings Platform { get; set; } = new();

    /// <summary>Audiencia de la Web del tenant.</summary>
    public AudienceSettings Tenant { get; set; } = new();

    /// <summary>Devuelve la configuración de la audiencia indicada.</summary>
    public AudienceSettings For(ClientAudience audience) => audience switch
    {
        ClientAudience.Platform => Platform,
        ClientAudience.Tenant => Tenant,
        _ => throw new ArgumentOutOfRangeException(nameof(audience), audience, "Audiencia de cliente no soportada.")
    };

    /// <summary>
    /// Resuelve la audiencia de un origen exacto (comparación ordinal). Un origen vacío,
    /// desconocido o compartido por ambas audiencias no resuelve.
    /// </summary>
    public bool TryResolve(string? origin, out ClientAudience audience)
    {
        audience = default;

        if (string.IsNullOrWhiteSpace(origin))
        {
            return false;
        }

        if (Platform.Origins.Contains(origin, StringComparer.Ordinal))
        {
            audience = ClientAudience.Platform;
            return true;
        }

        if (Tenant.Origins.Contains(origin, StringComparer.Ordinal))
        {
            audience = ClientAudience.Tenant;
            return true;
        }

        return false;
    }
}

/// <summary>Configuración de una audiencia: orígenes válidos y nombre de su cookie.</summary>
public sealed class AudienceSettings
{
    /// <summary>Nombre de la cookie HttpOnly que transporta el refresh token de la audiencia.</summary>
    public string CookieName { get; set; } = string.Empty;

    /// <summary>Orígenes exactos que representan la audiencia (sin path, query ni fragment).</summary>
    public List<string> Origins { get; set; } = [];
}
