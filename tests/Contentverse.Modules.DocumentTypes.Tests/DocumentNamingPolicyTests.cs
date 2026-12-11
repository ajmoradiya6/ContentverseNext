using System.Text.Json;
using Contentverse.Modules.DocumentTypes;

namespace Contentverse.Modules.DocumentTypes.Tests;

public sealed class DocumentNamingPolicyTests
{
    [Fact]
    public void Resolves_metadata_and_system_tokens_with_invariant_date_formatting()
    {
        var values = new Dictionary<string, object?>
        {
            ["policyNumber"] = Json("\"P-108882\""),
            ["customerName"] = "Jane Smith",
            ["submittedDate"] = new DateTimeOffset(2026, 8, 17, 10, 42, 0, TimeSpan.Zero),
            ["submissionReference"] = "CLM-2026-008421",
            ["documentTypeCode"] = "insurance-claim"
        };

        var result = DocumentNamingPolicy.Resolve(
            "Claim_{policyNumber}_{customerName}_{submittedDate:yyyyMMdd}_{submissionReference}",
            values,
            ["policyNumber", "customerName"]);

        Assert.True(result.IsValid);
        Assert.Equal("Claim_P-108882_Jane Smith_20260817_CLM-2026-008421", result.Name);
    }

    [Fact]
    public void Rejects_unknown_tokens_before_publication()
    {
        var result = DocumentNamingPolicy.ValidatePattern(
            "Claim_{unknownField}",
            ["policyNumber"]);

        var issue = Assert.Single(result.Issues);
        Assert.Equal("UnknownNamingToken", issue.Code);
        Assert.Equal("unknownField", issue.Token);
    }

    [Theory]
    [InlineData("Claim_{policyNumber")]
    [InlineData("Claim_policyNumber}")]
    [InlineData("Claim_{policyNumber}/Evidence")]
    public void Rejects_invalid_or_unsafe_patterns(string pattern)
    {
        var result = DocumentNamingPolicy.ValidatePattern(pattern, ["policyNumber"]);

        Assert.False(result.IsValid);
    }

    [Fact]
    public void Rejects_missing_values_without_silently_falling_back()
    {
        var result = DocumentNamingPolicy.Resolve(
            "Claim_{policyNumber}_{submissionReference}",
            new Dictionary<string, object?> { ["policyNumber"] = "P-108882" },
            ["policyNumber"]);

        Assert.False(result.IsValid);
        Assert.Null(result.Name);
        Assert.Contains(result.Issues, issue =>
            issue.Code == "NamingValueMissing" && issue.Token == "submissionReference");
    }

    [Fact]
    public void Rejects_path_injection_from_resolved_values()
    {
        var result = DocumentNamingPolicy.Resolve(
            "Claim_{customerName}",
            new Dictionary<string, object?> { ["customerName"] = "Customer/OtherFolder" },
            ["customerName"]);

        Assert.False(result.IsValid);
        Assert.Contains(result.Issues, issue => issue.Code == "DocumentNameUnsafe");
    }

    [Fact]
    public void Optional_blank_pattern_remains_compatible_with_existing_document_types()
    {
        var result = DocumentNamingPolicy.ValidatePattern(null, ["policyNumber"]);

        Assert.True(result.IsValid);
    }

    private static JsonElement Json(string value)
    {
        using var document = JsonDocument.Parse(value);
        return document.RootElement.Clone();
    }
}
