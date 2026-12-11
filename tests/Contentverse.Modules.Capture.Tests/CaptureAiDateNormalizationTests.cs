using System.Text.Json;
using Contentverse.Modules.DocumentTypes;
using Contentverse.Worker.BatchScanning;

namespace Contentverse.Modules.Capture.Tests;

public sealed class CaptureAiDateNormalizationTests
{
    [Theory]
    [InlineData("2026-06-05", "2026-06-05")]
    [InlineData("25/08/2026", "2026-08-25")]
    [InlineData("08/25/2026", "2026-08-25")]
    [InlineData("5 June 2026", "2026-06-05")]
    [InlineData("June 5, 2026", "2026-06-05")]
    [InlineData("06/06/2026", "2026-06-06")]
    [InlineData("29/02/2024", "2024-02-29")]
    public void Unambiguous_dates_use_the_date_field_storage_contract(string input, string expected)
    {
        Assert.True(CaptureAiDateNormalization.TryNormalizeDate(input, out var result));
        Assert.Equal(expected, result);
        var suggestion = CaptureAiDateNormalization.Normalize(Type(), JsonSerializer.Serialize(new
            { values = new { invoiceDate = input }, confidence = 0.99 }));
        var validated = DocumentMetadataValueValidator.Validate(Type(),
            suggestion.Values.Select(item => new DocumentMetadataInput(item.Key, item.Value)).ToArray());
        Assert.Equal(JsonSerializer.Serialize(expected), Assert.Single(validated).ValueJson);
    }

    [Theory]
    [InlineData("05/06/2026")]
    [InlineData("29/02/2026")]
    [InlineData("2026-02-30")]
    [InlineData("05/06/26")]
    [InlineData("not a date")]
    public void Ambiguous_or_invalid_dates_require_confirmation(string input)
    {
        var json = JsonSerializer.Serialize(new { values = new { invoiceDate = input }, confidence = 1 });
        var normalized = CaptureAiDateNormalization.Normalize(Type(), json);
        Assert.Null(normalized.Values["invoiceDate"]);
        Assert.Contains("invoiceDate", normalized.UnresolvedFields!);
        // Even optional fields must not silently discard an uncertain date during automatic capture.
        var automatic = CaptureAutomaticAi.Extract(json, Type(), new Dictionary<string, string?>(), new Dictionary<string, string?>());
        Assert.True(automatic.HasValidationErrors);
        Assert.Equal(0m, automatic.Confidence); // Persisted retries must still require review for unresolved optional dates.
    }

    [Fact]
    public void Explicit_model_uncertainty_wins_over_a_plausible_value_but_review_corrections_win()
    {
        const string json = """{"values":{"invoiceDate":"2026-06-05"},"confidence":0.99,"unresolvedFields":["invoiceDate"]}""";
        var result = CaptureAiDateNormalization.Normalize(Type(), json);
        Assert.Null(result.Values["invoiceDate"]);
        var automatic = CaptureAutomaticAi.Extract(json, Type(), new Dictionary<string, string?>(),
            new Dictionary<string, string?> { ["invoiceDate"] = "\"2026-05-06\"" });
        Assert.False(automatic.HasValidationErrors);
        Assert.Equal("\"2026-05-06\"", automatic.Metadata["invoiceDate"]);
    }

    [Fact]
    public void Normalization_is_idempotent_and_does_not_return_model_evidence()
    {
        const string json = """{"values":{"invoiceDate":"25/08/2026"},"confidence":0.99,"evidence":["private text"]}""";
        var normalized = CaptureAiDateNormalization.NormalizeJson(Type(), json);
        Assert.Equal(normalized, CaptureAiDateNormalization.NormalizeJson(Type(), normalized));
        Assert.DoesNotContain("evidence", normalized);
        Assert.DoesNotContain("private text", normalized);
        Assert.Contains("2026-08-25", normalized);
    }

    [Fact]
    public void Missing_optional_date_is_not_falsely_ambiguous()
    {
        const string json = """{"values":{"invoiceDate":null},"confidence":0.99,"unresolvedFields":[]}""";
        Assert.Empty(CaptureAiDateNormalization.Normalize(Type(), json).UnresolvedFields!);
        Assert.False(CaptureAutomaticAi.Extract(json, Type(), new Dictionary<string, string?>(), new Dictionary<string, string?>()).HasValidationErrors);
    }

    private static DocumentTypeDefinition Type() => new(Guid.NewGuid(), "tenant", "Invoice",
        DocumentTypeLifecycleStatus.Active, 1, "Invoice", null, null, DocumentTypeRoomScope.AllRooms,
        null, true, null, null, [], [new(Guid.NewGuid(), "invoiceDate", "Invoice Date", DocumentMetadataFieldType.Date,
            1, false, true, false, DocumentFieldUniquenessScope.None, null, [], null, false)], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
}
