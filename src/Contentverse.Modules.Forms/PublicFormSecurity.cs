using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Contentverse.Modules.Forms;

public static class PublicFormCapability
{
    public static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    public static string OtpHash(Guid challengeId, string code) => Convert.ToHexStringLower(
        Rfc2898DeriveBytes.Pbkdf2(code, challengeId.ToByteArray(), 100_000, HashAlgorithmName.SHA256, 32));

    public static bool Matches(string expectedHash, string actualHash)
        => expectedHash.Length == actualHash.Length && CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(expectedHash), Encoding.ASCII.GetBytes(actualHash));
}

public static class PublicFormResponseValidator
{
    public static string? Validate(JsonElement definition, JsonElement answers, bool requireComplete)
    {
        if (answers.ValueKind != JsonValueKind.Object) return "Answers must be an object.";
        var elements = InputElements(definition).ToDictionary(item => item.GetProperty("elementKey").GetString()!, StringComparer.OrdinalIgnoreCase);
        foreach (var property in answers.EnumerateObject())
            if (!elements.ContainsKey(property.Name)) return $"Field '{property.Name}' is not part of this published form.";
        foreach (var (key, element) in elements)
        {
            if (!answers.TryGetProperty(key, out var value) || IsEmpty(value)) continue;
            if (element.GetProperty("kind").GetString() is ("signature" or "initials") && !ValidSignature(value))
                return $"Capture a valid signature for field '{key}'.";
        }
        if (!requireComplete) return null;
        var states = FormRuleEvaluator.Evaluate(definition, answers);
        foreach (var (key, element) in elements)
        {
            if (element.GetProperty("kind").GetString() == "fileUpload" || !states[key].Visible) continue;
            var hasValue = answers.TryGetProperty(key, out var value) && !IsEmpty(value);
            if (states[key].Required && !hasValue) return $"Complete required field '{key}'.";
        }
        return null;
    }

    private static bool ValidSignature(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty("mode", out var mode)) return false;
        if (mode.GetString() == "typed") return value.TryGetProperty("value", out var typed) && typed.GetString() is { Length: >= 1 and <= 120 };
        if (mode.GetString() != "drawn" || !value.TryGetProperty("strokes", out var strokes)
            || strokes.ValueKind != JsonValueKind.Array || strokes.GetArrayLength() is < 1 or > 30) return false;
        var drawableStrokes = 0;
        foreach (var stroke in strokes.EnumerateArray())
        {
            if (stroke.ValueKind != JsonValueKind.Array || stroke.GetArrayLength() is < 1 or > 1000) return false;
            if (stroke.GetArrayLength() >= 2) drawableStrokes++;
            foreach (var point in stroke.EnumerateArray())
                if (!point.TryGetProperty("x", out var x) || !point.TryGetProperty("y", out var y)
                    || !x.TryGetDouble(out var px) || !y.TryGetDouble(out var py)
                    || !double.IsFinite(px) || !double.IsFinite(py) || px is < 0 or > 1 || py is < 0 or > 1) return false;
        }
        return drawableStrokes > 0;
    }

    private static IEnumerable<JsonElement> InputElements(JsonElement definition) => definition.GetProperty("pages").EnumerateArray()
        .SelectMany(page => page.GetProperty("elements").EnumerateArray())
        .Where(element => element.GetProperty("kind").GetString() is not ("heading" or "instructions" or "section" or "pageBreak"));
    private static bool IsEmpty(JsonElement value) => value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
        || value.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(value.GetString())
        || value.ValueKind == JsonValueKind.Array && value.GetArrayLength() == 0
        || value.ValueKind == JsonValueKind.False;
}

public enum FormUploadChunkDecision { Append, ExactReplay }

public static class PublicFormUploadProtocol
{
    public static FormUploadChunkDecision Validate(long receivedBytes, long totalBytes, long offset, int length,
        string sha256, int? existingLength = null, string? existingSha256 = null)
    {
        if (offset < receivedBytes)
        {
            if (existingLength == length && string.Equals(existingSha256, sha256, StringComparison.OrdinalIgnoreCase))
                return FormUploadChunkDecision.ExactReplay;
            throw new FormConcurrencyException($"Upload expects byte offset {receivedBytes}.");
        }
        if (offset != receivedBytes || length <= 0 || offset + length > totalBytes)
            throw new FormConcurrencyException($"Upload expects byte offset {receivedBytes}.");
        return FormUploadChunkDecision.Append;
    }
}
