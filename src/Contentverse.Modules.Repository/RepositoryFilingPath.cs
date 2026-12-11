using System.Text.Json;
using System.Text.RegularExpressions;

namespace Contentverse.Modules.Repository;

/// <summary>
/// Validates and resolves logical repository folder paths from canonical
/// Document Type value JSON. It returns metadata segments only and never a
/// filesystem or object-store path.
/// </summary>
public static partial class RepositoryFilingPath
{
    public const int MaximumPatternLength = 1000;
    public const int MaximumDepth = 20;
    public const int MaximumSegmentLength = 255;

    public static void ValidatePattern(
        string? pattern,
        IReadOnlyCollection<string>? allowedFieldKeys = null)
    {
        if (string.IsNullOrWhiteSpace(pattern)) return;
        if (pattern.Length > MaximumPatternLength)
            throw new ArgumentException(
                $"Destination path pattern must not exceed {MaximumPatternLength:N0} characters.");
        var segments = Split(pattern);
        if (segments.Count > MaximumDepth)
            throw new ArgumentException($"Destination path cannot exceed {MaximumDepth} folders.");
        foreach (var token in TokenRegex().Matches(pattern).Select(match => match.Groups[1].Value))
            if (allowedFieldKeys is not null &&
                !allowedFieldKeys.Contains(token, StringComparer.OrdinalIgnoreCase))
                throw new ArgumentException(
                    $"Destination path field '{{{token}}}' is not part of the selected Document Type.");
        var withoutTokens = TokenRegex().Replace(pattern, "value");
        if (withoutTokens.Contains('{') || withoutTokens.Contains('}'))
            throw new ArgumentException("Destination path contains an invalid field placeholder.");
        foreach (var segment in Split(withoutTokens)) ValidateSegment(segment);
    }

    public static IReadOnlyList<string> Resolve(
        string? pattern,
        IReadOnlyDictionary<string, string?> canonicalMetadataJson)
    {
        if (string.IsNullOrWhiteSpace(pattern)) return [];
        ValidatePattern(pattern);
        var resolved = TokenRegex().Replace(pattern, match =>
        {
            var key = match.Groups[1].Value;
            if (!TryGetValue(canonicalMetadataJson, key, out var valueJson) ||
                string.IsNullOrWhiteSpace(valueJson))
                throw new ArgumentException($"Destination path requires index field '{key}'.");
            var value = DisplayValue(valueJson);
            if (string.IsNullOrWhiteSpace(value))
                throw new ArgumentException($"Destination path requires index field '{key}'.");
            ValidateSegment(value);
            return value;
        });
        var segments = Split(resolved);
        foreach (var segment in segments) ValidateSegment(segment);
        return segments;
    }

    private static bool TryGetValue(
        IReadOnlyDictionary<string, string?> values,
        string key,
        out string? value)
    {
        foreach (var pair in values)
        {
            if (!string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase)) continue;
            value = pair.Value;
            return true;
        }
        value = null;
        return false;
    }

    private static IReadOnlyList<string> Split(string value) => value
        .Replace('\\', '/')
        .Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string DisplayValue(string valueJson)
    {
        try
        {
            using var document = JsonDocument.Parse(valueJson);
            return document.RootElement.ValueKind switch
            {
                JsonValueKind.String => document.RootElement.GetString() ?? string.Empty,
                JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False =>
                    document.RootElement.ToString(),
                JsonValueKind.Array => string.Join(" - ", document.RootElement.EnumerateArray().Select(item =>
                    item.ValueKind == JsonValueKind.String ? item.GetString() : item.ToString())),
                _ => string.Empty
            };
        }
        catch (JsonException)
        {
            // Capture has historically accepted unwrapped scalar text from old
            // profiles. Preserve that compatibility while all new form values
            // enter through canonical Document Type validation.
            return valueJson;
        }
    }

    private static void ValidateSegment(string segment)
    {
        var value = segment.Trim();
        if (value.Length is 0 or > MaximumSegmentLength)
            throw new ArgumentException(
                $"Each destination folder must contain 1 to {MaximumSegmentLength} characters.");
        if (value is "." or ".." || value.IndexOfAny(['/', '\\', '\0']) >= 0 || value.Any(char.IsControl))
            throw new ArgumentException($"Destination folder '{value}' contains unsafe characters.");
    }

    [GeneratedRegex(@"\{([A-Za-z][A-Za-z0-9_.-]{0,127})\}", RegexOptions.CultureInvariant)]
    private static partial Regex TokenRegex();
}
