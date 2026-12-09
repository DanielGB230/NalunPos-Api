using Pos.Application.Common.Attributes;
using Pos.Application.Common.Authorization;
using Pos.Application.Common.Interfaces;
using Pos.Application.Platform.Tenants.DTOs;
using Pos.Domain.Common;

namespace Pos.Application.Platform.Tenants.Commands.UpdateTenant;

/// <summary>
/// Comando para actualizar el nombre comercial de un Tenant existente.
/// El documento fiscal no es modificable por este caso de uso.
/// </summary>
[AllowsNoTenant]
[HasPermission(Permissions.Platform.Tenants.Update)]
public record UpdateTenantCommand(Guid Id, string Name) : ICommand<Result<TenantDto>>;
