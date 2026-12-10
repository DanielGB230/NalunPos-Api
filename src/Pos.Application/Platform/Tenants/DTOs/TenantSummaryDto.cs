namespace Pos.Application.Platform.Tenants.DTOs;

/// <summary>
/// Contadores agregados de Tenants para las tarjetas y pestañas de la consola de plataforma.
/// </summary>
/// <param name="Total">Total de tenants registrados.</param>
/// <param name="Active">Tenants activos.</param>
/// <param name="PendingProvisioning">Tenants en aprovisionamiento.</param>
/// <param name="Suspended">Tenants suspendidos.</param>
/// <param name="CreatedThisMonth">Tenants creados en el mes UTC en curso.</param>
public sealed record TenantSummaryDto(
    int Total,
    int Active,
    int PendingProvisioning,
    int Suspended,
    int CreatedThisMonth);
