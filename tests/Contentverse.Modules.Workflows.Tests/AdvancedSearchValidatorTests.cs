using Contentverse.Modules.Repository;

namespace Contentverse.Modules.Workflows.Tests;

public sealed class AdvancedSearchValidatorTests
{
    private static readonly Guid RoomId = Guid.NewGuid();
    private static readonly Guid TypeId = Guid.NewGuid();

    [Fact]
    public void EnsureValid_AcceptsTypedSearchableField()
    {
        AdvancedSearchValidator.EnsureValid(
            Request(new("amount", AdvancedSearchOperator.GreaterThanOrEqual, "1250.50")),
            [Field("amount", "Amount", "Currency")]);
    }

    [Fact]
    public void EnsureValid_RejectsFieldMissingFromServerCatalog()
    {
        var exception = Assert.Throws<AdvancedSearchValidationException>(
            () => AdvancedSearchValidator.EnsureValid(
                Request(new("secret", AdvancedSearchOperator.Equals, "classified")), []));

        Assert.Contains("not searchable", exception.Message);
    }

    [Fact]
    public void EnsureValid_RejectsOperatorForFieldType()
    {
        Assert.Throws<AdvancedSearchValidationException>(
            () => AdvancedSearchValidator.EnsureValid(
                Request(new("approved", AdvancedSearchOperator.Contains, "true")),
                [Field("approved", "Approved", "Checkbox")]));
    }

    [Fact]
    public void EnsureValid_RejectsInvalidNumber()
    {
        var exception = Assert.Throws<AdvancedSearchValidationException>(
            () => AdvancedSearchValidator.EnsureValid(
                Request(new("amount", AdvancedSearchOperator.Equals, "twelve")),
                [Field("amount", "Amount", "Number")]));

        Assert.Contains("requires a number", exception.Message);
    }

    [Fact]
    public void EnsureValid_AcceptsSystemWorkflowFieldWithoutDocumentType()
    {
        var request = new AdvancedSearchRequest(new(RoomId, null, null, null, null, null,
            [new("system.missingEvidenceCount", AdvancedSearchOperator.GreaterThan, "0")]), 0, 50);
        AdvancedSearchValidator.EnsureValid(request,
            [new(Guid.Empty, "Evidence", "system.missingEvidenceCount",
                "Missing Evidence Count", "Number", [], "Evidence", true)]);
    }

    [Fact]
    public void EnsureValid_StillRequiresDocumentTypeForCustomerIndexField()
    {
        var request = new AdvancedSearchRequest(new(RoomId, null, null, null, null, null,
            [new("amount", AdvancedSearchOperator.GreaterThan, "0")]), 0, 50);
        Assert.Throws<AdvancedSearchValidationException>(() =>
            AdvancedSearchValidator.EnsureValid(request, [Field("amount", "Amount", "Number")]));
    }

    private static AdvancedSearchRequest Request(AdvancedSearchFieldCriterion criterion)
        => new(new(RoomId, TypeId, null, null, null, null, [criterion]), 0, 50);

    private static AdvancedSearchField Field(string key, string label, string type)
        => new(TypeId, "Reports", key, label, type, []);
}
