using FluentValidation.TestHelper;
using Pos.Application.Platform.Tenants.Queries.GetTenants;
using Pos.Domain.Enums;
using Xunit;

namespace Pos.Application.Tests.Platform.Tenants;

public class GetTenantsQueryValidatorTests
{
    private readonly GetTenantsQueryValidator _validator = new();

    [Fact]
    public void Validate_EmptyQuery_ShouldNotHaveValidationErrors()
    {
        var result = _validator.TestValidate(new GetTenantsQuery());

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void Validate_UndefinedStatus_ShouldFailWithStableCode()
    {
        var result = _validator.TestValidate(new GetTenantsQuery(Status: (TenantStatus)99));

        result.ShouldHaveValidationErrorFor(x => x.Status)
            .WithErrorCode(GetTenantsQueryValidator.StatusInvalidCode);
    }

    [Theory]
    [InlineData((TenantListSort)99)]
    [InlineData((TenantListSort)(-1))]
    public void Validate_UndefinedSort_ShouldFailWithStableCode(TenantListSort sort)
    {
        var result = _validator.TestValidate(new GetTenantsQuery(Sort: sort));

        result.ShouldHaveValidationErrorFor(x => x.Sort)
            .WithErrorCode(GetTenantsQueryValidator.SortInvalidCode);
    }

    [Fact]
    public void Validate_CreatedFromAfterCreatedTo_ShouldFailWithStableCode()
    {
        var result = _validator.TestValidate(new GetTenantsQuery(
            CreatedFrom: new DateTime(2026, 6, 2, 0, 0, 0, DateTimeKind.Utc),
            CreatedTo: new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc)));

        result.ShouldHaveValidationErrorFor(x => x.CreatedTo)
            .WithErrorCode(GetTenantsQueryValidator.InvalidDateRangeCode);
    }

    [Fact]
    public void Validate_EqualCreatedFromAndCreatedTo_ShouldBeValid()
    {
        var instant = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);

        var result = _validator.TestValidate(new GetTenantsQuery(
            CreatedFrom: instant,
            CreatedTo: instant));

        result.ShouldNotHaveValidationErrorFor(x => x.CreatedTo);
    }

    [Fact]
    public void Validate_TooLongSearchTerm_ShouldFailWithStableCode()
    {
        string searchTerm = new('a', GetTenantsQueryValidator.MaxSearchTermLength + 1);

        var result = _validator.TestValidate(new GetTenantsQuery(SearchTerm: searchTerm));

        result.ShouldHaveValidationErrorFor(x => x.SearchTerm)
            .WithErrorCode(GetTenantsQueryValidator.SearchTermTooLongCode);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public void Validate_PageSizeOutOfRange_ShouldFailWithStableCode(int pageSize)
    {
        var result = _validator.TestValidate(new GetTenantsQuery(PageSize: pageSize));

        result.ShouldHaveValidationErrorFor(x => x.PageSize)
            .WithErrorCode(GetTenantsQueryValidator.PageSizeOutOfRangeCode);
    }
}
