using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Pos.Application.IntegrationEvents.Contracts;
using Pos.Application.IntegrationEvents.Contracts.V1;
using Pos.Domain.Common;
using Pos.Domain.DomainEvents;
using Pos.Domain.Entities;
using Pos.Infrastructure.Persistence.Outbox;

namespace Pos.Infrastructure.Persistence.Interceptors;

/// <summary>
/// Interceptor de EF Core para el patrón Transactional Outbox (Sección 10).
/// Captura los eventos de dominio producidos por los agregados antes del Commit de la transacción
/// y los transforma a eventos de integración guardados en la tabla OutboxMessages.
/// </summary>
public class InsertOutboxMessagesInterceptor : SaveChangesInterceptor
{
    private readonly Pos.Application.Common.Interfaces.ICurrentTenantContext _tenantContext;

    public InsertOutboxMessagesInterceptor(Pos.Application.Common.Interfaces.ICurrentTenantContext tenantContext)
    {
        _tenantContext = tenantContext;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        if (eventData.Context != null)
        {
            ConvertDomainEventsToOutboxMessages(eventData.Context, _tenantContext.TenantId);
        }

        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    public override InterceptionResult<int> SavingChanges(
        DbContextEventData eventData,
        InterceptionResult<int> result)
    {
        if (eventData.Context != null)
        {
            ConvertDomainEventsToOutboxMessages(eventData.Context, _tenantContext.TenantId);
        }

        return base.SavingChanges(eventData, result);
    }

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        ClearDomainEvents(eventData.Context);
        return base.SavedChanges(eventData, result);
    }

    public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        ClearDomainEvents(eventData.Context);
        return base.SavedChangesAsync(eventData, result, cancellationToken);
    }

    public override void SaveChangesFailed(DbContextErrorEventData eventData)
    {
        RemoveUnsavedOutboxMessages(eventData.Context);
        base.SaveChangesFailed(eventData);
    }

    public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        RemoveUnsavedOutboxMessages(eventData.Context);
        return base.SaveChangesFailedAsync(eventData, cancellationToken);
    }

    private static void ClearDomainEvents(DbContext? context)
    {
        if (context == null) return;

        var entries = context.ChangeTracker
            .Entries()
            .Where(entry => entry.Entity is AggregateRoot<Guid> agg && agg.DomainEvents.Count > 0)
            .ToList();

        foreach (var entry in entries)
        {
            if (entry.Entity is AggregateRoot<Guid> aggregate)
            {
                aggregate.ClearDomainEvents();
            }
        }
    }

    private static void RemoveUnsavedOutboxMessages(DbContext? context)
    {
        if (context == null) return;

        var addedOutboxEntries = context.ChangeTracker
            .Entries<OutboxMessage>()
            .Where(e => e.State == EntityState.Added)
            .ToList();

        foreach (var entry in addedOutboxEntries)
        {
            entry.State = EntityState.Detached;
        }
    }

    private static void ConvertDomainEventsToOutboxMessages(DbContext context, Guid? currentTenantId)
    {
        var outboxMessages = new List<OutboxMessage>();

        // Obtener todos los agregados que tengan eventos de dominio pendientes
        var entries = context.ChangeTracker
            .Entries()
            .Where(entry => entry.Entity is AggregateRoot<Guid> agg && agg.DomainEvents.Count > 0)
            .ToList();

        foreach (var entry in entries)
        {
            if (entry.Entity is AggregateRoot<Guid> aggregate)
            {
                foreach (var domainEvent in aggregate.DomainEvents)
                {
                    var effectiveTenantId = (domainEvent as ITenantTargetedDomainEvent)?.TenantId
                        ?? currentTenantId
                        ?? (aggregate as ITenantOwnedEntity)?.TenantId
                        ?? (aggregate as IOptionalTenantOwnedEntity)?.TenantId;

                    var integrationEvent = MapDomainEventToIntegrationEvent(domainEvent, effectiveTenantId);
                    if (integrationEvent != null)
                    {
                        string jsonContent = JsonSerializer.Serialize(integrationEvent, integrationEvent.GetType());
                        var message = OutboxMessage.Create(
                            integrationEvent.Id,
                            effectiveTenantId,
                            integrationEvent.GetType().AssemblyQualifiedName ?? integrationEvent.GetType().Name,
                            jsonContent,
                            integrationEvent.OccurredOnUtc
                        );

                        outboxMessages.Add(message);
                    }
                }
            }
        }

        if (outboxMessages.Count > 0)
        {
            context.Set<OutboxMessage>().AddRange(outboxMessages);
        }
    }

    [SuppressMessage("Quality", "CA1859:Use concrete types when possible for improved performance", Justification = "Se requiere el tipo de interfaz de abstracción IIntegrationEvent para el mapeo polimórfico de eventos de integración.")]
    private static IIntegrationEvent? MapDomainEventToIntegrationEvent(IDomainEvent domainEvent, Guid? effectiveTenantId)
    {
        return domainEvent switch
        {
            SaleCompletedDomainEvent saleEvent => new SaleCompletedIntegrationEventV1(
                Guid.NewGuid(),
                saleEvent.SaleId,
                saleEvent.ReceiptNumber,
                saleEvent.TotalAmount,
                saleEvent.Currency,
                saleEvent.OccurredOnUtc
            ),
            UserRoleChangedDomainEvent userRoleEvent => new UserRoleChangedIntegrationEventV1(
                Guid.NewGuid(),
                userRoleEvent.UserId,
                userRoleEvent.OldRoleId,
                userRoleEvent.NewRoleId,
                userRoleEvent.TenantId,
                userRoleEvent.TenantId,
                userRoleEvent.OccurredOnUtc
            ),
            UserStatusChangedDomainEvent userStatusEvent => new UserStatusChangedIntegrationEventV1(
                Guid.NewGuid(),
                userStatusEvent.UserId,
                userStatusEvent.TenantId,
                userStatusEvent.IsActive,
                userStatusEvent.OccurredOnUtc
            ),
            TenantStatusChangedDomainEvent tenantStatusEvent => new TenantStatusChangedIntegrationEventV1(
                Guid.NewGuid(),
                tenantStatusEvent.TenantId,
                tenantStatusEvent.OldStatus.ToString(),
                tenantStatusEvent.NewStatus.ToString(),
                tenantStatusEvent.OccurredOnUtc
            ),
            ProductStatusChangedDomainEvent productStatusEvent => new ProductStatusChangedIntegrationEventV1(
                Guid.NewGuid(),
                productStatusEvent.ProductId,
                productStatusEvent.TenantId,
                productStatusEvent.IsActive,
                productStatusEvent.OccurredOnUtc
            ),
            InventoryMovementRecordedDomainEvent inventoryMovementEvent => new InventoryMovementRecordedIntegrationEventV1(
                Guid.NewGuid(),
                inventoryMovementEvent.MovementId,
                inventoryMovementEvent.ProductId,
                inventoryMovementEvent.WarehouseId,
                inventoryMovementEvent.Quantity,
                inventoryMovementEvent.MovementType.ToString(),
                inventoryMovementEvent.ReferenceId,
                effectiveTenantId ?? PlatformScope.TenantId,
                new DateTimeOffset(inventoryMovementEvent.OccurredOnUtc, TimeSpan.Zero)
            ),
            PurchaseOrderSentDomainEvent poSentEvent => new PurchaseOrderSentIntegrationEventV1(
                Guid.NewGuid(),
                poSentEvent.PurchaseOrderId,
                poSentEvent.TenantId,
                poSentEvent.SupplierId,
                poSentEvent.WarehouseId,
                poSentEvent.OrderNumber,
                poSentEvent.OccurredOnUtc
            ),
            PurchaseOrderCancelledDomainEvent poCancelledEvent => new PurchaseOrderCancelledIntegrationEventV1(
                Guid.NewGuid(),
                poCancelledEvent.PurchaseOrderId,
                poCancelledEvent.TenantId,
                poCancelledEvent.SupplierId,
                poCancelledEvent.WarehouseId,
                poCancelledEvent.OrderNumber,
                poCancelledEvent.PreviousStatus.ToString(),
                poCancelledEvent.OccurredOnUtc
            ),
            _ => null
        };
    }
}
