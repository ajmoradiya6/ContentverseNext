using System.Text.Json;
using Contentverse.Modules.Forms;
using Xunit;

namespace Contentverse.Modules.Forms.Tests;

public sealed class PublicFormSecurityTests
{
    [Fact]
    public void Opaque_capabilities_do_not_match_after_substitution()
    {
        Assert.NotEqual(PublicFormCapability.Hash("tenant-a-secret"), PublicFormCapability.Hash("tenant-b-secret"));
        Assert.False(PublicFormCapability.Matches(PublicFormCapability.Hash("tenant-a-secret"), PublicFormCapability.Hash("tenant-b-secret")));
    }

    [Fact]
    public void Otp_hash_is_bound_to_challenge_and_code()
    {
        var first = Guid.NewGuid(); var second = Guid.NewGuid();
        var expected = PublicFormCapability.OtpHash(first, "123456");
        Assert.True(PublicFormCapability.Matches(expected, PublicFormCapability.OtpHash(first, "123456")));
        Assert.False(PublicFormCapability.Matches(expected, PublicFormCapability.OtpHash(second, "123456")));
        Assert.False(PublicFormCapability.Matches(expected, PublicFormCapability.OtpHash(first, "654321")));
    }

    [Fact]
    public void Unknown_answer_field_is_rejected()
    {
        using var definition = Definition(); using var answers = JsonDocument.Parse("""{"name":"Ada","adminOverride":true}""");
        Assert.Contains("not part", PublicFormResponseValidator.Validate(definition.RootElement, answers.RootElement, false));
    }

    [Fact]
    public void Missing_required_answer_is_rejected_only_at_completion()
    {
        using var definition = Definition(); using var answers = JsonDocument.Parse("{}");
        Assert.Null(PublicFormResponseValidator.Validate(definition.RootElement, answers.RootElement, false));
        Assert.Contains("required", PublicFormResponseValidator.Validate(definition.RootElement, answers.RootElement, true));
    }

    [Fact]
    public void Out_of_range_signature_points_are_rejected()
    {
        using var definition = Definition(); using var answers = JsonDocument.Parse("""{"name":"Ada","signature":{"mode":"drawn","strokes":[[{"x":0.1,"y":0.2},{"x":9,"y":0.3}]]}}""");
        Assert.Contains("valid signature", PublicFormResponseValidator.Validate(definition.RootElement, answers.RootElement, true));
    }

    [Fact]
    public void Bounded_signature_is_accepted()
    {
        using var definition = Definition(); using var answers = JsonDocument.Parse("""{"name":"Ada","signature":{"mode":"drawn","strokes":[[{"x":0.1,"y":0.2},{"x":0.9,"y":0.3}]]}}""");
        Assert.Null(PublicFormResponseValidator.Validate(definition.RootElement, answers.RootElement, true));
    }

    [Fact]
    public void Accidental_tap_before_a_drawn_signature_is_ignored()
    {
        using var definition = Definition(); using var answers = JsonDocument.Parse("""{"name":"Ada","signature":{"mode":"drawn","strokes":[[{"x":0.2,"y":0.2}],[{"x":0.1,"y":0.2},{"x":0.9,"y":0.3}]]}}""");
        Assert.Null(PublicFormResponseValidator.Validate(definition.RootElement, answers.RootElement, true));
    }

    [Fact]
    public void Exact_chunk_replay_is_idempotent()
    {
        Assert.Equal(FormUploadChunkDecision.ExactReplay,
            PublicFormUploadProtocol.Validate(100, 200, 0, 100, new string('a', 64), 100, new string('a', 64)));
    }

    [Theory]
    [InlineData(100, 200, 0, 100)]
    [InlineData(100, 200, 150, 50)]
    [InlineData(100, 200, 100, 101)]
    public void Offset_tampering_fails_closed(long received, long total, long offset, int length)
    {
        Assert.Throws<FormConcurrencyException>(() => PublicFormUploadProtocol.Validate(
            received, total, offset, length, new string('b', 64), 100, new string('a', 64)));
    }

    private static JsonDocument Definition() => JsonDocument.Parse("""
        {"schemaVersion":"1.0","title":"Secure intake","pages":[{"pageKey":"page_1","title":"Details","elements":[
          {"elementKey":"name","kind":"shortText","label":"Name","required":true},
          {"elementKey":"signature","kind":"signature","label":"Signature","required":true}
        ]}],"rules":[],"pdfLayout":null}
        """);
}
