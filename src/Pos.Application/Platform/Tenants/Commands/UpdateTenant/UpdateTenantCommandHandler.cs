using Pos.Application.Common.Interfaces;
using Pos.Application.Platform.Tenants.DTOs;
using Pos.Domain.Common;
using Pos.Domain.Exceptions;
using Pos.Domain.Interfaces;

namespace Pos.Application.Platform.Tenants.Commands.UpdateTenant;

/// <summary>
/// Handler del caso de uso de actualización del nombre comercial de un Tenant por parte del SuperAdmin.
/// </summary>
public class UpdateTenantCommandHandler : ICommandHandler<UpdateTenantCommand, Result<TenantDto>>
{
    private readonly ITenantRepository _tenantRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _timeProvider;

    public UpdateTenantCommandHandler(
        ITenantRepository tenantRepository,
        IUnitOfWork unitOfWork,
        TimeProvider timeProvider)
    {
        _tenantRepository = tenantRepository ?? throw new ArgumentNullException(nameof(tenantRepository));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task<Result<TenantDto>> HandleAsync(UpdateTenantCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var t = await _tenantRepository.GetByIdAsync(request.Id, cancellationToken);
        if (t is null)
        {
            return Result.Fail<TenantDto>(DomainError.NotFound(
                "Tenant.NotFound",
                $"No se encontró el tenant con el ID '{request.Id}'."));
        }

        try
        {
            t.UpdateName(request.Name, _timeProvider);
        }
        catch (DomainException exception)
        {
            return Result.Fail<TenantDto>(DomainError.Validation("Tenant.Invalid", exception.Message));
        }

        _tenantRepository.Update(t);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result.Ok(new TenantDto(
            t.Id,
            t.Name,
            t.TaxId.Value,
            t.Status,
            t.CreatedAtUtc));
    }
}
