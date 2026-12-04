namespace Pos.Api.Contracts.Requests;

public record CreateWarehouseRequest(
    Guid BranchId,
    string Name,
    bool IsDefault,
    string? Description = null
);
