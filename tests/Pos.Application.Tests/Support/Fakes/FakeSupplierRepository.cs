namespace Pos.Application.Tests.Support.Fakes;

using Pos.Domain.Entities;
using Pos.Domain.Interfaces;
using Pos.Domain.Models;
using Pos.Domain.ValueObjects;

public sealed class FakeSupplierRepository : ISupplierRepository
{
    /// <summary>Colección en memoria de proveedores.</summary>
    public List<Supplier> Suppliers { get; } = [];

    public Task<Supplier?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult(Suppliers.FirstOrDefault(s => s.Id == id));
    public Task<Supplier?> GetByTaxIdAsync(TaxId taxId, CancellationToken cancellationToken = default) => Task.FromResult(Suppliers.FirstOrDefault(s => s.TaxId.Value == taxId.Value));
    public Task<bool> ExistsByTaxIdAsync(TaxId taxId, Guid? excludeId = null, CancellationToken cancellationToken = default) => Task.FromResult(Suppliers.Any(s => s.TaxId.Value == taxId.Value && (excludeId == null || s.Id != excludeId.Value)));
    public Task AddAsync(Supplier supplier, CancellationToken cancellationToken = default) { Suppliers.Add(supplier); return Task.CompletedTask; }
    public void Update(Supplier supplier) { }
    public void Delete(Supplier supplier) => Suppliers.Remove(supplier);
    public Task<(IReadOnlyList<Supplier> Items, int TotalCount)> GetPagedAsync(SupplierListFilter filter, CancellationToken cancellationToken = default) => Task.FromResult<(IReadOnlyList<Supplier>, int)>((Suppliers, Suppliers.Count));

    public Task<SupplierSummary> GetSummaryAsync(CancellationToken cancellationToken = default)
    {
        int total = Suppliers.Count;
        int active = Suppliers.Count(s => s.IsActive);
        return Task.FromResult(new SupplierSummary(total, active, total - active));
    }
}
