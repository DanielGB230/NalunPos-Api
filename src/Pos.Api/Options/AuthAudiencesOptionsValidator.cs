using Microsoft.Extensions.Options;
using Pos.Application.Common.Authentication;

namespace Pos.Api.Options;

/// <summary>
/// Único mecanismo de validación de <see cref="AuthAudiencesOptions"/> (fail-fast en el
/// arranque). Comprueba que cada audiencia tenga orígenes válidos y una cookie propia,
/// que ningún origen se comparta entre audiencias y que todos estén declarados en
/// <c>CorsSettings:AllowedOrigins</c>.
/// </summary>
public sealed class AuthAudiencesOptionsValidator : IValidateOptions<AuthAudiencesOptions>
{
    private const string InvalidCookieNameCharacters = "()<>@,;:\\\"/[]?={} \t";

    private readonly IConfiguration _configuration;

    public AuthAudiencesOptionsValidator(IConfiguration configuration)
    {
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
    }

    public ValidateOptionsResult Validate(string? name, AuthAudiencesOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var errors = new List<string>();
        var seenOrigins = new HashSet<string>(StringComparer.Ordinal);

        ValidateAudience("Platform", options.Platform, seenOrigins, errors);
        ValidateAudience("Tenant", options.Tenant, seenOrigins, errors);

        if (options.Platform is not null &&
            options.Tenant is not null &&
            !string.IsNullOrEmpty(options.Platform.CookieName) &&
            string.Equals(options.Platform.CookieName, options.Tenant.CookieName, StringComparison.Ordinal))
        {
            errors.Add(
                "Auth:Audiences: las audiencias Platform y Tenant no pueden compartir el mismo CookieName. " +
                "Cada audiencia debe tener su propia cookie para no reutilizar sesiones.");
        }

        // La validación estructural de CORS pertenece a CorsOriginsOptionsValidator.
        // Solo se cruza la consistencia cuando esa base es válida: así un origen CORS
        // inválido produce un único error (el de su propio validador), no uno por opción.
        string[] allowedOrigins = _configuration
            .GetSection($"{CorsSettings.SectionName}:AllowedOrigins")
            .Get<string[]>() ?? [];
        if (seenOrigins.Count > 0 &&
            allowedOrigins.Length > 0 &&
            allowedOrigins.All(CorsOriginsRules.IsValidOrigin))
        {
            foreach (string origin in seenOrigins)
            {
                if (!allowedOrigins.Contains(origin, StringComparer.Ordinal))
                {
                    errors.Add(
                        $"Auth:Audiences: el origen '{origin}' no está declarado en CorsSettings:AllowedOrigins. " +
                        "Los orígenes de audiencia deben ser un subconjunto de los orígenes CORS permitidos.");
                }
            }
        }

        return errors.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(errors);
    }

    private static void ValidateAudience(
        string audienceName,
        AudienceSettings? settings,
        HashSet<string> seenOrigins,
        List<string> errors)
    {
        string key = $"{AuthAudiencesOptions.SectionName}:{audienceName}";

        if (settings is null)
        {
            errors.Add($"{key}: la audiencia es requerida.");
            return;
        }

        if (string.IsNullOrWhiteSpace(settings.CookieName))
        {
            errors.Add($"{key}:CookieName es requerido.");
        }
        else if (!IsValidCookieName(settings.CookieName))
        {
            errors.Add(
                $"{key}:CookieName '{settings.CookieName}' no es un nombre de cookie válido (token RFC 6265).");
        }

        if (settings.Origins is null || settings.Origins.Count == 0)
        {
            errors.Add($"{key}:Origins no puede estar vacío. Configure al menos un origen para la audiencia.");
            return;
        }

        foreach (string origin in settings.Origins)
        {
            if (!CorsOriginsRules.IsValidOrigin(origin))
            {
                errors.Add(
                    $"{key}:Origins: origen inválido '{origin}'. Debe ser URI absoluta con esquema http o https y host " +
                    "presente, sin path (ni \"/\"), query, fragment ni userinfo; tampoco se admite \"*\" ni \"null\".");
                continue;
            }

            if (!seenOrigins.Add(origin))
            {
                errors.Add(
                    $"{key}:Origins: el origen '{origin}' está repetido o pertenece a otra audiencia. " +
                    "Cada origen debe identificar exactamente una audiencia.");
            }
        }
    }

    /// <summary>Token RFC 6265: sin separadores, espacios ni caracteres de control.</summary>
    private static bool IsValidCookieName(string value)
    {
        foreach (char character in value)
        {
            if (character <= 0x20 || character >= 0x7F ||
                InvalidCookieNameCharacters.Contains(character))
            {
                return false;
            }
        }

        return true;
    }
}
