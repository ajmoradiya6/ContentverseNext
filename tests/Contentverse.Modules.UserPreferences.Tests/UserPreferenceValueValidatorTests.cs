using System.Text.Json;

namespace Contentverse.Modules.UserPreferences.Tests;

public sealed class UserPreferenceValueValidatorTests
{
    [Fact]
    public void Validate_AcceptsIntegerWithinConfiguredRange()
    {
        var value = Json("25");
        var validation = Json("""{"minimum":10,"maximum":200}""");

        UserPreferenceValueValidator.Validate(UserPreferenceValueType.Integer, value, validation);
    }

    [Fact]
    public void Validate_RejectsIntegerOutsideConfiguredRange()
    {
        var value = Json("500");
        var validation = Json("""{"minimum":10,"maximum":200}""");

        Assert.Throws<ArgumentException>(() =>
            UserPreferenceValueValidator.Validate(UserPreferenceValueType.Integer, value, validation));
    }

    [Fact]
    public void Validate_AcceptsEnumValueIgnoringCase()
    {
        var value = Json("\"automatic\"");
        var validation = Json("""{"enum":["Automatic","Lightweight","BroadFormat"]}""");

        UserPreferenceValueValidator.Validate(UserPreferenceValueType.String, value, validation);
    }

    [Fact]
    public void Validate_RejectsUnknownEnumValue()
    {
        var value = Json("\"UnsupportedVendor\"");
        var validation = Json("""{"enum":["Automatic","Lightweight","BroadFormat"]}""");

        Assert.Throws<ArgumentException>(() =>
            UserPreferenceValueValidator.Validate(UserPreferenceValueType.String, value, validation));
    }

    [Fact]
    public void Validate_RejectsWrongJsonPrimitiveType()
    {
        var value = Json("\"25\"");
        var validation = Json("{}");

        Assert.Throws<ArgumentException>(() =>
            UserPreferenceValueValidator.Validate(UserPreferenceValueType.Integer, value, validation));
    }

    [Fact]
    public void Validate_RejectsIntegerOutsideAllowedSet()
    {
        var value = Json("16");
        var validation = Json("""{"enum":[1,8,24,32]}""");

        Assert.Throws<ArgumentException>(() =>
            UserPreferenceValueValidator.Validate(UserPreferenceValueType.Integer, value, validation));
    }

    [Fact]
    public void Validate_RejectsInvalidUriFormat()
    {
        var value = Json("\"not-a-url\"");
        var validation = Json("""{"format":"uri"}""");

        Assert.Throws<ArgumentException>(() =>
            UserPreferenceValueValidator.Validate(UserPreferenceValueType.String, value, validation));
    }

    private static JsonElement Json(string value)
    {
        using var document = JsonDocument.Parse(value);
        return document.RootElement.Clone();
    }
}
