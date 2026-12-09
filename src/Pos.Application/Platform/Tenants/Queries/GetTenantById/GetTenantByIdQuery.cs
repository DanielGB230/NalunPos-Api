using Pos.Application.Common.Attributes;
using Pos.Application.Common.Authorization;
using Pos.Application.Common.Interfaces;
using Pos.Application.Platform.Tenants.DTOs;
using Pos.Domain.Common;

namespace Pos.Application.Platform.Tenants.Queries.GetTenantById;

/// <summary>
/// Query para obtener el detalle de un Tenant por su identificador.
/// Se usa para precargar la edición en la consola de plataforma.
/// </summary>
[HasPermission(Permissions.Platform.Tenants.View)]
public record GetTenantByIdQuery(Guid Id) : IQuery<Result<TenantDto>>;
