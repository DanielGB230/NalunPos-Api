using Pos.Domain.Enums;

namespace Pos.Api.Contracts.Requests;

public record GetTenantsRequest : PaginationRequest
{
    /// <summary>Término de búsqueda por nombre o documento fiscal (máximo 100 caracteres).</summary>
    public string? SearchTerm { get; init; }

    /// <summary>Estado exacto del tenant. Un valor no reconocido devuelve 400 con code Tenant.StatusInvalid.</summary>
    public TenantStatus? Status { get; init; }

    /// <summary>Orden del listado. Un valor no reconocido devuelve 400 con code Tenant.SortInvalid.</summary>
    public TenantListSort Sort { get; init; } = TenantListSort.CreatedDesc;

    /// <summary>
    /// Límite inferior inclusivo del rango de creación: <c>CreatedAtUtc &gt;= createdFrom</c>.
    /// Debe ser un instante UTC con offset explícito (por ejemplo, <c>2026-01-01T00:00:00Z</c>).
    /// </summary>
    public DateTime? CreatedFrom { get; init; }

    /// <summary>
    /// Límite superior EXCLUSIVO del rango de creación: <c>CreatedAtUtc &lt; createdTo</c>.
    /// Debe ser un instante UTC con offset explícito (por ejemplo, <c>2026-02-01T00:00:00Z</c>).
    /// Para un día local completo se envía el inicio del día siguiente.
    /// </summary>
    public DateTime? CreatedTo { get; init; }
};

public record CreateTenantRequest(
    string Name,
    string DocumentNumber,
    string BaseCurrency,
    string AdminEmail,
    string AdminPassword
);

/// <summary>
/// Request de actualización de un Tenant. Solo admite el nombre comercial;
/// el documento fiscal no es modificable.
/// </summary>
public record UpdateTenantRequest(string Name);
