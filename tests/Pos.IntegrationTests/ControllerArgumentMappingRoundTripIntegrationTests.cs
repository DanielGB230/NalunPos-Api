using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Pos.Application.Common.Authorization;
using Pos.IntegrationTests.Fixtures;
using Xunit;

namespace Pos.IntegrationTests;

/// <summary>
/// Pruebas HTTP reales contra SQL Server para detectar mapeos posicionales incorrectos entre
/// los requests de los controllers y los Commands/Queries: se crea y edita por HTTP y se lee
/// por GET comparando todos los campos del DTO. No se siembra vía DbContext.
/// </summary>
[Collection("IntegrationTests")]
public class ControllerArgumentMappingRoundTripIntegrationTests
{
    private readonly MsSqlTestFixture _fixture;

    public ControllerArgumentMappingRoundTripIntegrationTests(MsSqlTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task Supplier_CreateAndEdit_RoundTripsEveryFieldThroughHttpGet()
    {
        using var factory = new MsSqlWebApplicationFactory(_fixture.ConnectionString);
        var (client, _, _) = await AuthenticatedClientFactory.CreateAuthenticatedClientAsync(
            factory,
            permissions:
            [
                Permissions.Suppliers.View,
                Permissions.Suppliers.Create,
                Permissions.Suppliers.Update
            ]);

        using (client)
        {
            string suffix = Guid.NewGuid().ToString("N")[..8];

            var create = new SupplierPayload(
                Name: $"Proveedor {suffix}",
                ContactName: $"Contacto {suffix}",
                Email: $"proveedor-{suffix}@example.com",
                Phone: "+51911112222",
                TaxId: $"T{suffix.ToUpperInvariant()}01",
                TaxCountryCode: "PE",
                Street: $"Av. Creacion {suffix}",
                City: "Lima",
                ZipCode: "15001",
                Country: "PE");

            var createResponse = await client.PostAsJsonAsync("/api/v1/suppliers", create.ToRequest());
            string createBody = await createResponse.Content.ReadAsStringAsync();
            Assert.True(
                createResponse.StatusCode == HttpStatusCode.Created,
                $"POST /api/v1/suppliers devolvió {(int)createResponse.StatusCode}: {createBody}");

            Guid id = ReadId(createBody);
            await AssertSupplierAsync(client, id, create, expectUpdatedAt: false);

            var update = new SupplierPayload(
                Name: $"Proveedor Editado {suffix}",
                ContactName: $"Contacto Editado {suffix}",
                Email: $"editado-{suffix}@example.com",
                Phone: "+51933334444",
                TaxId: $"U{suffix.ToUpperInvariant()}02",
                TaxCountryCode: "MX",
                Street: $"Av. Actualizada {suffix}",
                City: "Arequipa",
                ZipCode: "04001",
                Country: "MX");

            var updateResponse = await client.PatchAsJsonAsync($"/api/v1/suppliers/{id}", update.ToRequest());
            string updateBody = await updateResponse.Content.ReadAsStringAsync();
            Assert.True(
                updateResponse.StatusCode == HttpStatusCode.OK,
                $"PATCH /api/v1/suppliers/{id} devolvió {(int)updateResponse.StatusCode}: {updateBody}");

            await AssertSupplierAsync(client, id, update, expectUpdatedAt: true);
        }
    }

    [Fact]
    public async Task Branch_CreateAndEdit_RoundTripsEveryFieldThroughHttpGet()
    {
        using var factory = new MsSqlWebApplicationFactory(_fixture.ConnectionString);
        var (client, _, _) = await AuthenticatedClientFactory.CreateAuthenticatedClientAsync(
            factory,
            permissions:
            [
                Permissions.Branches.View,
                Permissions.Branches.Create,
                Permissions.Branches.Update
            ]);

        using (client)
        {
            string suffix = Guid.NewGuid().ToString("N")[..8];

            var create = new BranchPayload(
                Name: $"Sucursal {suffix}",
                Street: $"Calle Creacion {suffix}",
                City: "Lima",
                ZipCode: "15001",
                Country: "PE",
                PhoneNumber: "+5111112222");

            var createResponse = await client.PostAsJsonAsync("/api/v1/branches", create.ToRequest());
            string createBody = await createResponse.Content.ReadAsStringAsync();
            Assert.True(
                createResponse.StatusCode == HttpStatusCode.Created,
                $"POST /api/v1/branches devolvió {(int)createResponse.StatusCode}: {createBody}");

            Guid id = ReadId(createBody);
            await AssertBranchAsync(client, id, create, expectUpdatedAt: false);

            var update = new BranchPayload(
                Name: $"Sucursal Editada {suffix}",
                Street: $"Calle Actualizada {suffix}",
                City: "Cusco",
                ZipCode: "08002",
                Country: "CL",
                PhoneNumber: "+5199998888");

            var updateResponse = await client.PatchAsJsonAsync($"/api/v1/branches/{id}", update.ToRequest());
            string updateBody = await updateResponse.Content.ReadAsStringAsync();
            Assert.True(
                updateResponse.StatusCode == HttpStatusCode.OK,
                $"PATCH /api/v1/branches/{id} devolvió {(int)updateResponse.StatusCode}: {updateBody}");

            await AssertBranchAsync(client, id, update, expectUpdatedAt: true);
        }
    }

    private sealed record SupplierPayload(
        string Name,
        string ContactName,
        string Email,
        string Phone,
        string TaxId,
        string TaxCountryCode,
        string Street,
        string City,
        string ZipCode,
        string Country)
    {
        public object ToRequest() => new
        {
            name = Name,
            contactName = ContactName,
            email = Email,
            phone = Phone,
            street = Street,
            city = City,
            country = Country,
            zipCode = ZipCode,
            taxIdValue = TaxId,
            taxCountryCode = TaxCountryCode
        };
    }

    private sealed record BranchPayload(
        string Name,
        string Street,
        string City,
        string ZipCode,
        string Country,
        string PhoneNumber)
    {
        public object ToRequest() => new
        {
            name = Name,
            street = Street,
            city = City,
            country = Country,
            zipCode = ZipCode,
            phoneNumber = PhoneNumber
        };
    }

    private static Guid ReadId(string body)
    {
        using var document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty("id").GetGuid();
    }

    private static async Task AssertSupplierAsync(
        HttpClient client,
        Guid id,
        SupplierPayload expected,
        bool expectUpdatedAt)
    {
        var response = await client.GetAsync($"/api/v1/suppliers/{id}");
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(
            response.StatusCode == HttpStatusCode.OK,
            $"GET /api/v1/suppliers/{id} devolvió {(int)response.StatusCode}: {body}");

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;

        Assert.Equal(id, root.GetProperty("id").GetGuid());
        Assert.Equal(expected.Name, root.GetProperty("name").GetString());
        Assert.Equal(expected.ContactName, root.GetProperty("contactName").GetString());
        Assert.Equal(expected.Email, root.GetProperty("email").GetString());
        Assert.Equal(expected.Phone, root.GetProperty("phone").GetString());
        Assert.Equal(expected.TaxId, root.GetProperty("taxId").GetString());
        Assert.Equal(expected.TaxCountryCode, root.GetProperty("taxCountryCode").GetString());
        Assert.Equal(expected.Street, root.GetProperty("street").GetString());
        Assert.Equal(expected.City, root.GetProperty("city").GetString());
        Assert.Equal(expected.ZipCode, root.GetProperty("zipCode").GetString());
        Assert.Equal(expected.Country, root.GetProperty("country").GetString());
        Assert.True(root.GetProperty("isActive").GetBoolean());
        Assert.True(root.GetProperty("createdAtUtc").GetDateTime() > DateTime.MinValue);

        var updatedAt = root.GetProperty("updatedAtUtc");
        if (expectUpdatedAt)
        {
            Assert.NotEqual(JsonValueKind.Null, updatedAt.ValueKind);
            Assert.True(updatedAt.GetDateTime() > DateTime.MinValue);
        }
        else
        {
            Assert.Equal(JsonValueKind.Null, updatedAt.ValueKind);
        }
    }

    private static async Task AssertBranchAsync(
        HttpClient client,
        Guid id,
        BranchPayload expected,
        bool expectUpdatedAt)
    {
        var response = await client.GetAsync($"/api/v1/branches/{id}");
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(
            response.StatusCode == HttpStatusCode.OK,
            $"GET /api/v1/branches/{id} devolvió {(int)response.StatusCode}: {body}");

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;

        Assert.Equal(id, root.GetProperty("id").GetGuid());
        Assert.Equal(expected.Name, root.GetProperty("name").GetString());
        Assert.Equal(expected.Street, root.GetProperty("street").GetString());
        Assert.Equal(expected.City, root.GetProperty("city").GetString());
        Assert.Equal(expected.ZipCode, root.GetProperty("zipCode").GetString());
        Assert.Equal(expected.Country, root.GetProperty("country").GetString());
        Assert.Equal(expected.PhoneNumber, root.GetProperty("phoneNumber").GetString());
        Assert.True(root.GetProperty("isActive").GetBoolean());
        Assert.True(root.GetProperty("createdAtUtc").GetDateTime() > DateTime.MinValue);

        var updatedAt = root.GetProperty("updatedAtUtc");
        if (expectUpdatedAt)
        {
            Assert.NotEqual(JsonValueKind.Null, updatedAt.ValueKind);
            Assert.True(updatedAt.GetDateTime() > DateTime.MinValue);
        }
        else
        {
            Assert.Equal(JsonValueKind.Null, updatedAt.ValueKind);
        }
    }
}
