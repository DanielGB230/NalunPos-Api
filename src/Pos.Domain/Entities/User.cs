using Pos.Domain.Common;
using Pos.Domain.DomainEvents;
using Pos.Domain.Exceptions;
using Pos.Domain.ValueObjects;

namespace Pos.Domain.Entities;

/// <summary>
/// Agregado Raíz para Usuario del Sistema POS SaaS Multi-Tenant.
/// Encapsulamiento estricto. TenantId es nullable (null ÚNICAMENTE para SuperAdmin).
/// </summary>
public class User : AggregateRoot<Guid>, IOptionalTenantOwnedEntity
{
    public Email Email { get; private set; } = null!;
    public PasswordHash PasswordHash { get; private set; } = null!;
    public Guid RoleId { get; private set; }
    public Guid? TenantId { get; private set; }
    public string FirstName { get; private set; } = string.Empty;
    public string LastName { get; private set; } = string.Empty;
    public bool IsActive { get; private set; } = true;
    public int FailedLoginAttempts { get; private set; }
    public DateTime? LockoutEndUtc { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? UpdatedAtUtc { get; private set; }

    public string FullName => $"{FirstName} {LastName}".Trim();

    /// <summary>
    /// Indica si la cuenta está temporalmente bloqueada en el instante indicado.
    /// Un bloqueo vencido no bloquea; el contador de fallos solo se reinicia con un login exitoso.
    /// </summary>
    public bool IsLockedOutAt(DateTime utcNow) => LockoutEndUtc is { } endUtc && endUtc > utcNow;

    private User()
    {
    }

    private User(
        Guid id,
        Email email,
        PasswordHash passwordHash,
        Guid roleId,
        Guid? tenantId,
        string firstName,
        string lastName,
        TimeProvider timeProvider) : base(id)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        Email = email ?? throw new DomainException("El correo electrónico es requerido.");
        PasswordHash = passwordHash ?? throw new DomainException("El hash de la contraseña es requerido.");
        
        if (roleId == Guid.Empty) throw new DomainException("El RoleId no puede estar vacío.");
        RoleId = roleId;
        TenantId = tenantId;
        FirstName = firstName?.Trim() ?? string.Empty;
        LastName = lastName?.Trim() ?? string.Empty;
        IsActive = true;
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        CreatedAtUtc = utcNow;

        RaiseDomainEvent(new UserCreatedDomainEvent(Id, Email.Value, RoleId, TenantId, CreatedAtUtc));
    }

    public static User Create(
        Email email,
        PasswordHash passwordHash,
        Guid roleId,
        Guid? tenantId,
        TimeProvider timeProvider)
    {
        return Create(email, passwordHash, roleId, tenantId, string.Empty, string.Empty, timeProvider);
    }

    public static User Create(
        Email email,
        PasswordHash passwordHash,
        Guid roleId,
        Guid? tenantId,
        string firstName,
        string lastName,
        TimeProvider timeProvider)
    {
        return new User(Guid.CreateVersion7(), email, passwordHash, roleId, tenantId, firstName, lastName, timeProvider);
    }

    public static User Create(
        string email,
        string passwordHash,
        Guid roleId,
        Guid? tenantId,
        TimeProvider timeProvider)
    {
        return Create(email, passwordHash, roleId, tenantId, string.Empty, string.Empty, timeProvider);
    }

    public static User Create(
        string email,
        string passwordHash,
        Guid roleId,
        Guid? tenantId,
        string firstName,
        string lastName,
        TimeProvider timeProvider)
    {
        return Create(new Email(email), new PasswordHash(passwordHash), roleId, tenantId, firstName, lastName, timeProvider);
    }

    public void UpdateDetails(string firstName, string lastName, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        FirstName = firstName?.Trim() ?? string.Empty;
        LastName = lastName?.Trim() ?? string.Empty;
        UpdatedAtUtc = timeProvider.GetUtcNow().UtcDateTime;
    }

    public void UpdateEmail(Email newEmail, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        Email = newEmail ?? throw new DomainException("El correo electrónico no puede ser nulo.");
        UpdatedAtUtc = timeProvider.GetUtcNow().UtcDateTime;
    }

    public void UpdatePassword(PasswordHash newPasswordHash, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        PasswordHash = newPasswordHash ?? throw new DomainException("El hash de la contraseña no puede ser nulo.");
        UpdatedAtUtc = timeProvider.GetUtcNow().UtcDateTime;
    }

    /// <summary>
    /// Reemplaza el hash almacenado como parte de una actualización transparente de la
    /// política de hashing (rehash) durante un login ya autenticado.
    /// <para>
    /// No representa un cambio de contraseña: solo reemplaza el hash, no emite eventos de
    /// dominio ni actualiza <see cref="UpdatedAtUtc"/>, porque ningún actor modificó la
    /// credencial; únicamente se migra su formato/coste. Para un cambio real de contraseña
    /// debe usarse <see cref="UpdatePassword"/>.
    /// </para>
    /// </summary>
    /// <param name="newPasswordHash">Hash ya calculado con la política vigente. No puede ser nulo.</param>
    public void RehashPassword(PasswordHash newPasswordHash)
    {
        PasswordHash = newPasswordHash ?? throw new DomainException("El hash de la contraseña no puede ser nulo.");
    }

    public void ChangeRole(Guid newRoleId, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        if (newRoleId == Guid.Empty) throw new DomainException("El RoleId no puede estar vacío.");
        if (TenantId.HasValue && newRoleId == Role.SuperAdminRoleId)
        {
            throw new DomainException("Un usuario de tenant no puede recibir el rol de plataforma SuperAdmin.");
        }

        if (RoleId == newRoleId)
        {
            return;
        }

        var oldRoleId = RoleId;

        RoleId = newRoleId;
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        UpdatedAtUtc = utcNow;

        RaiseDomainEvent(new UserRoleChangedDomainEvent(
            Id,
            oldRoleId,
            newRoleId,
            TenantId,
            UpdatedAtUtc.Value));
    }

    public void Activate(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        if (IsActive) return;

        IsActive = true;
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        UpdatedAtUtc = utcNow;
        RaiseDomainEvent(new UserStatusChangedDomainEvent(Id, TenantId, IsActive, UpdatedAtUtc.Value));
    }

    public void Deactivate(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        if (!IsActive) return;

        IsActive = false;
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        UpdatedAtUtc = utcNow;
        RaiseDomainEvent(new UserStatusChangedDomainEvent(Id, TenantId, IsActive, UpdatedAtUtc.Value));
    }
}
