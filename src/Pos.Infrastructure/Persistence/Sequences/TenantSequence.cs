using Pos.Domain.Common;

namespace Pos.Infrastructure.Persistence.Sequences;

/// <summary>
/// Fila de contador secuencial por tenant. La clave es (TenantId, Name) y el
/// incremento se hace de forma atómica con <c>MERGE ... OUTPUT</c> en SQL Server.
/// Es una entidad de infraestructura: no participa del dominio de negocio, pero
/// implementa <see cref="ITenantOwnedEntity"/> para heredar el filtro global y RLS.
/// </summary>
public sealed class TenantSequence : ITenantOwnedEntity
{
    public Guid TenantId { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public long LastValue { get; private set; }
    public byte[] RowVersion { get; private set; } = [];

    private TenantSequence()
    {
    }
}
