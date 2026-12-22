using Pos.Application.Tests.Support.Fakes;
using Pos.Application.Common.Interfaces;
using Pos.Application.Platform.Tenants.DTOs;
using Pos.Application.Platform.Tenants.Queries.GetTenants;
using Pos.Domain.Entities;
using Xunit;

namespace Pos.Application.Tests.Platform.Tenants;

public class GetTenantsQueryHandlerTests
{
    private readonly FakeTenantRepository _tenantRepository = new();
    private readonly GetTenantsQueryHandler _handler;

    public GetTenantsQueryHandlerTests()
    {
        _handler = new GetTenantsQueryHandler(_tenantRepository);
    }

    [Fact]
    public async Task HandleAsync_ShouldReturnPagedTenants()
    {
        // Arrange
        _tenantRepository.Tenants.Add(Tenant.Create("Tenant Alpha S.A.", "20100000001", "USD", TimeProvider.System));
        _tenantRepository.Tenants.Add(Tenant.Create("Tenant Beta EIRL", "20100000002", "USD", TimeProvider.System));

        var query = new GetTenantsQuery(1, 10, null);

        // Act
        var result = await _handler.HandleAsync(query, CancellationToken.None);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(2, result.TotalCount);
        Assert.Equal(2, result.Items.Count);
        // El orden por defecto (CreatedDesc) desempata por Id, que es aleatorio en el fake:
        // la prueba verifica contenido, no una posición que dependa del Guid generado.
        Assert.Contains(result.Items, item =>
            item.Name == "Tenant Alpha S.A." && item.DocumentNumber == "20100000001");
        Assert.Contains(result.Items, item =>
            item.Name == "Tenant Beta EIRL" && item.DocumentNumber == "20100000002");
    }

}
