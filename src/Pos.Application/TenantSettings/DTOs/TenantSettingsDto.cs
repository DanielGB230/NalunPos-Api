namespace Pos.Application.TenantSettings.DTOs;

/// <summary>
/// Configuración visible del tenant actual. La moneda base es inmutable tras el aprovisionamiento.
/// </summary>
public record TenantSettingsDto(string BaseCurrency);
