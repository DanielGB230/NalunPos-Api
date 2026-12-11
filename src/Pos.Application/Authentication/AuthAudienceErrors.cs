using Pos.Domain.Common;

namespace Pos.Application.Authentication;

/// <summary>
/// Errores estables de la audiencia del cliente, referenciables por la capa API
/// sin literales duplicados.
/// </summary>
public static class AuthAudienceErrors
{
    /// <summary>No se pudo resolver la audiencia a partir de <c>Origin</c>.</summary>
    public const string UnresolvedCode = "Auth.AudienceUnresolved";

    /// <summary>El usuario no pertenece a la audiencia del cliente.</summary>
    public const string MismatchCode = "Auth.AudienceMismatch";

    /// <summary>Falta <c>Origin</c> o no corresponde a ninguna audiencia configurada (400).</summary>
    public static DomainError Unresolved => DomainError.Validation(
        UnresolvedCode,
        "No se pudo determinar la audiencia del cliente a partir del encabezado Origin.");

    /// <summary>El rol/tenant del usuario no corresponde a la audiencia (403).</summary>
    public static DomainError Mismatch => DomainError.Forbidden(
        MismatchCode,
        "El usuario no pertenece a la audiencia del cliente.");
}
