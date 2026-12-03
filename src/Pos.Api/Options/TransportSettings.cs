namespace Pos.Api.Options;

/// <summary>
/// Configuración del transporte HTTP (F1.I.2.b, ADR 0037).
/// <c>RequireHttps</c> decide si se emiten HSTS y se redirige HTTP a HTTPS.
/// El valor por defecto es <c>true</c> (secure by default); sólo Development y Testing
/// lo desactivan explícitamente.
/// </summary>
public sealed class TransportSettings
{
    public const string SectionName = "Transport";

    /// <summary>
    /// Activa HSTS y la redirección HTTP a HTTPS. Por defecto <c>true</c>.
    /// </summary>
    public bool RequireHttps { get; set; } = true;
}
