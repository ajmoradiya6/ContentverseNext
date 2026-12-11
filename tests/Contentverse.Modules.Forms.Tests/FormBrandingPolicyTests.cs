using Contentverse.Modules.Forms;
using Xunit;

namespace Contentverse.Modules.Forms.Tests;

public sealed class FormBrandingPolicyTests
{
    [Theory]
    [InlineData("#111827", "#ffffff")]
    [InlineData("#facc15", "#111827")]
    [InlineData("#2563EB", "#ffffff")]
    public void AccessibleColor_selects_readable_foreground(string color, string expected)
    {
        var result = FormBrandingPolicy.AccessibleColor(color);
        Assert.Equal(color.ToLowerInvariant(), result.Color);
        Assert.Equal(expected, result.Foreground);
    }

    [Theory]
    [InlineData("blue")]
    [InlineData("#12345")]
    [InlineData("#zzzzzz")]
    public void AccessibleColor_rejects_invalid_values(string color)
    {
        var error = Assert.Throws<FormValidationException>(() => FormBrandingPolicy.AccessibleColor(color));
        Assert.Equal("BrandColorInvalid", error.Code);
    }

    [Fact]
    public void SafeSupportUrl_requires_https()
    {
        Assert.Equal("https://example.com/help", FormBrandingPolicy.SafeSupportUrl("https://example.com/help"));
        Assert.Throws<FormValidationException>(() => FormBrandingPolicy.SafeSupportUrl("http://example.com"));
        Assert.Throws<FormValidationException>(() => FormBrandingPolicy.SafeSupportUrl("javascript:alert(1)"));
    }

    [Fact]
    public void Embed_origins_are_exact_normalized_and_deduplicated()
    {
        var result=FormEmbedPolicy.NormalizeOrigins([" HTTPS://Portal.Example.com ","https://portal.example.com","http://localhost:5173"]);
        Assert.Equal(["http://localhost:5173","https://portal.example.com"],result);
    }

    [Theory]
    [InlineData("https://*.example.com")]
    [InlineData("https://example.com/path")]
    [InlineData("http://example.com")]
    [InlineData("javascript:alert(1)")]
    [InlineData("https://user:password@example.com")]
    public void Embed_origins_reject_unsafe_or_non_origin_values(string value)
    {
        var error=Assert.Throws<FormValidationException>(()=>FormEmbedPolicy.NormalizeOrigins([value]));
        Assert.Equal("EmbedOriginInvalid",error.Code);
    }

    [Theory]
    [InlineData(" Forms.Example.COM. ", "forms.example.com")]
    [InlineData("intake.customer.co.uk", "intake.customer.co.uk")]
    public void Custom_domain_normalizes_valid_dns_names(string value,string expected)
    {
        Assert.Equal(expected,FormCustomDomainPolicy.NormalizeHostname(value));
    }

    [Theory]
    [InlineData("localhost")]
    [InlineData("127.0.0.1")]
    [InlineData("*.example.com")]
    [InlineData("https://forms.example.com")]
    [InlineData("-forms.example.com")]
    public void Custom_domain_rejects_non_public_or_malformed_hosts(string value)
    {
        var error=Assert.Throws<FormValidationException>(()=>FormCustomDomainPolicy.NormalizeHostname(value));
        Assert.Equal("CustomDomainInvalid",error.Code);
    }

    [Fact]
    public void Custom_domain_origin_requires_a_web_origin()
    {
        Assert.Equal("https://contentverse.example.com",FormCustomDomainPolicy.NormalizeContentverseOrigin("HTTPS://Contentverse.Example.com"));
        Assert.Equal("http://localhost:5173",FormCustomDomainPolicy.NormalizeContentverseOrigin("http://localhost:5173"));
        Assert.Throws<FormValidationException>(()=>FormCustomDomainPolicy.NormalizeContentverseOrigin("http://contentverse.example.com"));
        Assert.Throws<FormValidationException>(()=>FormCustomDomainPolicy.NormalizeContentverseOrigin("https://contentverse.example.com/path"));
    }
}
