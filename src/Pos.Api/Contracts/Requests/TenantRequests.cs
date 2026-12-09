namespace Pos.Api.Contracts.Requests;

public record GetTenantsRequest : PaginationRequest
{
    public string? SearchTerm { get; init; }
    public string? Status { get; init; }
}

public record CreateTenantRequest(
    string Name,
    string DocumentNumber,
    string AdminEmail,
    string AdminPassword
);

/// <summary>
/// Request de actualización de un Tenant. Solo admite el nombre comercial;
/// el documento fiscal no es modificable.
/// </summary>
public record UpdateTenantRequest(string Name);
