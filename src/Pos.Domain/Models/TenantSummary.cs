namespace Pos.Domain.Models;

/// <summary>
/// Contadores agregados de Tenants calculados en una sola consulta agrupada.
/// </summary>
/// <param name="Total">Total de tenants de la plataforma.</param>
/// <param name="Active">Tenants en estado <c>Active</c>.</param>
/// <param name="PendingProvisioning">Tenants en estado <c>PendingProvisioning</c>.</param>
/// <param name="Suspended">Tenants en estado <c>Suspended</c>.</param>
/// <param name="CreatedThisMonth">Tenants creados en el mes UTC en curso.</param>
public sealed record TenantSummary(
    int Total,
    int Active,
    int PendingProvisioning,
    int Suspended,
    int CreatedThisMonth);
