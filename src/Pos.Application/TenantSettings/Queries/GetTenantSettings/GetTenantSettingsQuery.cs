using Pos.Application.Common.Attributes;
using Pos.Application.Common.Interfaces;
using Pos.Application.TenantSettings.DTOs;
using Pos.Domain.Common;

namespace Pos.Application.TenantSettings.Queries.GetTenantSettings;

/// <summary>
/// Query de la configuración del tenant actual. Solo exige un usuario autenticado
/// perteneciente a un tenant; el tenant se resuelve del token, nunca de la solicitud.
/// </summary>
[RequiresTenant]
[AuthenticatedOnly]
public record GetTenantSettingsQuery : IQuery<Result<TenantSettingsDto>>;
