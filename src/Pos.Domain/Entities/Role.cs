using Pos.Domain.Common;
using Pos.Domain.DomainEvents;
using Pos.Domain.Exceptions;

namespace Pos.Domain.Entities;

/// <summary>
/// Agregado para Rol y Permisos (RBAC).
/// Completamente desacoplado de Microsoft.AspNetCore.Identity.
/// </summary>
public class Role : AggregateRoot<Guid>, IPlatformScopedEntity
{
    public static readonly Guid SuperAdminRoleId = Guid.Parse("00000000-0000-0000-0000-000000000001");
    public const string SuperAdminRoleName = PlatformRoles.SuperAdmin;

    private readonly List<string> _permissions = [];

    public Guid TenantId { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public string? Description { get; private set; }

    public IReadOnlyCollection<string> Permissions => _permissions.AsReadOnly();

    /// <summary>
    /// Indica si el rol es un rol de sistema (SuperAdmin o uno de los cuatro roles canónicos del tenant).
    /// Los roles de sistema no son editables por casos de uso de aplicación: su composición solo puede
    /// sincronizarse desde los seeders canónicos mediante <see cref="SyncSystemPermissions"/>.
    /// </summary>
    public bool IsSystemRole => Id == SuperAdminRoleId || RoleNames.IsTenantSystemRole(Name);

    private Role()
    {
    }

    private Role(Guid id, Guid tenantId, string name, string? description, IEnumerable<string>? permissions, TimeProvider timeProvider) : base(id)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        TenantId = tenantId;
        SetName(name);
        Description = description?.Trim();
        if (permissions != null)
        {
            _permissions.AddRange(permissions.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()));
        }

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        RaiseDomainEvent(new RoleCreatedDomainEvent(Id, Name, utcNow));
    }

    public static Role Create(Guid tenantId, string name, TimeProvider timeProvider)
    {
        return Create(tenantId, name, null, null, timeProvider);
    }

    public static Role Create(Guid tenantId, string name, string? description, TimeProvider timeProvider)
    {
        return Create(tenantId, name, description, null, timeProvider);
    }

    public static Role Create(Guid tenantId, string name, string? description, IEnumerable<string>? permissions, TimeProvider timeProvider)
    {
        if (RoleNames.IsReserved(name))
        {
            throw new DomainException($"El nombre de rol '{name.Trim()}' está reservado para roles del sistema y no puede utilizarse en un rol personalizado.");
        }

        return new Role(Guid.NewGuid(), tenantId, name, description, permissions, timeProvider);
    }

    public static Role CreateSystemRole(Guid tenantId, string name, string? description, IEnumerable<string>? permissions, TimeProvider timeProvider)
    {
        Guid validTenantId = TenantGuard.RequireTenantId(tenantId, "un rol de sistema del tenant");

        if (string.IsNullOrWhiteSpace(name) || !RoleNames.TenantSystem.TryGetValue(name.Trim(), out string? canonicalName))
        {
            throw new DomainException($"El nombre '{name}' no corresponde a un rol de sistema válido del tenant.");
        }

        return new Role(Guid.NewGuid(), validTenantId, canonicalName, description, permissions, timeProvider);
    }

    public static Role CreatePlatformRole(Guid id, Guid tenantId, string name, TimeProvider timeProvider)
    {
        return CreatePlatformRole(id, tenantId, name, null, null, timeProvider);
    }

    public static Role CreatePlatformRole(Guid id, Guid tenantId, string name, string? description, TimeProvider timeProvider)
    {
        return CreatePlatformRole(id, tenantId, name, description, null, timeProvider);
    }

    public static Role CreatePlatformRole(Guid id, Guid tenantId, string name, string? description, IEnumerable<string>? permissions, TimeProvider timeProvider)
    {
        if (id != SuperAdminRoleId)
        {
            throw new DomainException("Un rol de plataforma solo puede crearse con el identificador canónico SuperAdminRoleId.");
        }

        if (tenantId != PlatformScope.TenantId)
        {
            throw new DomainException("Un rol de plataforma debe pertenecer al alcance de plataforma (PlatformScope.TenantId).");
        }

        if (string.IsNullOrEmpty(name) || !string.Equals(name, PlatformRoles.SuperAdmin, StringComparison.Ordinal))
        {
            throw new DomainException($"Un rol de plataforma solo puede crearse con el nombre canónico '{PlatformRoles.SuperAdmin}'.");
        }

        return new Role(id, tenantId, name, description, permissions, timeProvider);
    }

    public void UpdatePermissions(IEnumerable<string> permissions)
    {
        EnsureNotSystemRole();
        _permissions.Clear();
        if (permissions != null)
        {
            _permissions.AddRange(permissions.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()));
        }
    }

    /// <summary>
    /// Sincroniza el conjunto de permisos de un rol personalizado respecto a una colección objetivo.
    /// Garantiza idempotencia: agrega los permisos faltantes, retira los permisos obsoletos que ya no
    /// forman parte de la colección objetivo, deduplica y normaliza mayúsculas/minúsculas.
    /// Los roles de sistema no son editables por esta vía.
    /// </summary>
    /// <param name="targetPermissions">Colección de permisos deseada.</param>
    public void SyncPermissions(IEnumerable<string> targetPermissions)
    {
        EnsureNotSystemRole();
        SyncPermissionsCore(targetPermissions);
    }

    /// <summary>
    /// Sincroniza la composición canónica de un rol de sistema.
    /// Reservado exclusivamente a los seeders de infraestructura; no es una operación de edición
    /// de usuario. Falla si el rol no es de sistema.
    /// </summary>
    /// <param name="targetPermissions">Colección canónica de permisos del rol de sistema.</param>
    public void SyncSystemPermissions(IEnumerable<string> targetPermissions)
    {
        if (!IsSystemRole)
        {
            throw new DomainException("SyncSystemPermissions solo puede aplicarse a roles de sistema.");
        }

        SyncPermissionsCore(targetPermissions);
    }

    public void AddPermission(string permission)
    {
        EnsureNotSystemRole();
        if (string.IsNullOrWhiteSpace(permission)) return;
        string trimmed = permission.Trim();
        if (!_permissions.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
        {
            _permissions.Add(trimmed);
        }
    }

    public void RemovePermission(string permission)
    {
        EnsureNotSystemRole();
        if (string.IsNullOrWhiteSpace(permission)) return;
        _permissions.RemoveAll(p => string.Equals(p, permission.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    private void SyncPermissionsCore(IEnumerable<string> targetPermissions)
    {
        ArgumentNullException.ThrowIfNull(targetPermissions);

        var deduplicated = new HashSet<string>(
            targetPermissions.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()),
            StringComparer.OrdinalIgnoreCase);

        _permissions.RemoveAll(p => !deduplicated.Contains(p));

        foreach (var permission in deduplicated)
        {
            if (!_permissions.Contains(permission, StringComparer.OrdinalIgnoreCase))
            {
                _permissions.Add(permission);
            }
        }
    }

    private void EnsureNotSystemRole()
    {
        if (IsSystemRole)
        {
            throw new DomainException(
                $"El rol de sistema '{Name}' no es editable. Su composición solo puede sincronizarse desde el seeder canónico.");
        }
    }

    private void SetName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new DomainException("El nombre del rol no puede estar vacío.");
        }

        Name = name.Trim();
    }
}
