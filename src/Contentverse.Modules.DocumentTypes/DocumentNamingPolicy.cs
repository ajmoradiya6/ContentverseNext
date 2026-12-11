using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Contentverse.Modules.DocumentTypes;

public sealed record DocumentNamingIssue(string Code, string Message, string? Token = null);

public sealed record DocumentNamingResult(
    string? Name,
    IReadOnlyList<DocumentNamingIssue> Issues)
{
    public bool IsValid => Issues.Count == 0;
}

/// <summary>
/// Resolves governed document names from validated metadata and a small set of
/// explicitly supplied system values. The policy never reads environment,
/// tenant, repository, or provider state, so every intake channel receives the
/// same deterministic result.
/// </summary>
public static partial class DocumentNamingPolicy
{
    public const int MaximumPatternLength = 500;
    public const int MaximumNameLength = 512;

    public static readonly IReadOnlySet<string> SystemTokens = new HashSet<string>(
        ["submissionReference", "submittedDate", "documentTypeCode"],
        StringComparer.OrdinalIgnoreCase);

    public static DocumentNamingResult ValidatePattern(
        string? pattern,
        IReadOnlyCollection<string>? allowedMetadataTokens = null,
        bool required = false)
    {
        var issues = new List<DocumentNamingIssue>();
        if (string.IsNullOrWhiteSpace(pattern))
        {
            if (required)
                issues.Add(new("NamingPatternRequired", "A document naming pattern is required."));
            return new(null, issues);
        }

        if (pattern.Length > MaximumPatternLength)
            issues.Add(new("NamingPatternTooLong",
                $"Document naming pattern cannot exceed {MaximumPatternLength} characters."));

        var tokenMatches = TokenRegex().Matches(pattern);
        var withoutTokens = TokenRegex().Replace(pattern, "value");
        if (withoutTokens.Contains('{') || withoutTokens.Contains('}'))
            issues.Add(new("InvalidNamingPlaceholder",
                "Document naming pattern contains an invalid placeholder."));

        foreach (Match match in tokenMatches)
        {
            var token = match.Groups[1].Value;
            if (SystemTokens.Contains(token)) continue;
            if (allowedMetadataTokens is not null &&
                !allowedMetadataTokens.Contains(token, StringComparer.OrdinalIgnoreCase))
                issues.Add(new("UnknownNamingToken",
                    $"Document naming field '{{{token}}}' is not part of the selected Document Type.", token));
        }

        ValidateName(withoutTokens.Trim(), issues, validateLength: false);
        return new(null, Distinct(issues));
    }

    public static DocumentNamingResult Resolve(
        string? pattern,
        IReadOnlyDictionary<string, object?> values,
        IReadOnlyCollection<string>? allowedMetadataTokens = null,
        bool required = true)
    {
        var validation = ValidatePattern(pattern, allowedMetadataTokens, required);
        if (!validation.IsValid || string.IsNullOrWhiteSpace(pattern)) return validation;

        var issues = new List<DocumentNamingIssue>();
        var resolved = TokenRegex().Replace(pattern, match =>
        {
            var token = match.Groups[1].Value;
            var format = match.Groups[2].Success ? match.Groups[2].Value : null;
            if (!TryGetValue(values, token, out var rawValue) || IsEmpty(rawValue))
            {
                issues.Add(new("NamingValueMissing",
                    $"Document naming pattern requires a value for '{{{token}}}'.", token));
                return string.Empty;
            }

            try
            {
                return Format(rawValue, format);
            }
            catch (FormatException)
            {
                issues.Add(new("NamingFormatInvalid",
                    $"Document naming format for '{{{token}}}' is invalid.", token));
                return string.Empty;
            }
        }).Trim();

        ValidateName(resolved, issues, validateLength: true);
        return issues.Count == 0
            ? new(resolved, [])
            : new(null, Distinct(issues));
    }

    private static bool TryGetValue(
        IReadOnlyDictionary<string, object?> values,
        string token,
        out object? value)
    {
        foreach (var pair in values)
        {
            if (!string.Equals(pair.Key, token, StringComparison.OrdinalIgnoreCase)) continue;
            value = pair.Value;
            return true;
        }
        value = null;
        return false;
    }

    private static bool IsEmpty(object? value) => value switch
    {
        null => true,
        string text => string.IsNullOrWhiteSpace(text),
        JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } => true,
        JsonElement { ValueKind: JsonValueKind.String } element =>
            string.IsNullOrWhiteSpace(element.GetString()),
        _ => false
    };

    private static string Format(object? rawValue, string? format)
    {
        var value = UnwrapJson(rawValue);
        if (value is null) return string.Empty;
        if (string.IsNullOrWhiteSpace(format))
            return value switch
            {
                DateOnly date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                DateTime dateTime => dateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                DateTimeOffset dateTimeOffset => dateTimeOffset.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                IFormattable invariantValue => invariantValue.ToString(null, CultureInfo.InvariantCulture) ?? string.Empty,
                _ => value.ToString() ?? string.Empty
            };

        if (value is string text)
        {
            if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture,
                    DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeUniversal, out var dateTimeOffset))
                return dateTimeOffset.ToString(format, CultureInfo.InvariantCulture);
            if (decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var number))
                return number.ToString(format, CultureInfo.InvariantCulture);
            throw new FormatException();
        }

        return value is IFormattable formattedValue
            ? formattedValue.ToString(format, CultureInfo.InvariantCulture) ?? string.Empty
            : throw new FormatException();
    }

    private static object? UnwrapJson(object? value)
    {
        if (value is not JsonElement element) return value;
        return element.ValueKind switch
        {
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number when element.TryGetInt64(out var integer) => integer,
            JsonValueKind.Number when element.TryGetDecimal(out var number) => number,
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            JsonValueKind.Array => string.Join(" - ", element.EnumerateArray().Select(item =>
                UnwrapJson(item)?.ToString()).Where(item => !string.IsNullOrWhiteSpace(item))),
            _ => throw new FormatException()
        };
    }

    private static void ValidateName(
        string value,
        ICollection<DocumentNamingIssue> issues,
        bool validateLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            issues.Add(new("DocumentNameRequired", "Document name cannot be empty."));
            return;
        }
        if (validateLength && value.Length > MaximumNameLength)
            issues.Add(new("DocumentNameTooLong",
                $"Document name cannot exceed {MaximumNameLength} characters."));
        if (value is "." or ".." || value.IndexOfAny(['/', '\\', '\0']) >= 0 || value.Any(char.IsControl))
            issues.Add(new("DocumentNameUnsafe",
                "Document name contains a path separator or unsafe control character."));
    }

    private static IReadOnlyList<DocumentNamingIssue> Distinct(
        IEnumerable<DocumentNamingIssue> issues) => issues
        .DistinctBy(issue => (issue.Code, issue.Token, issue.Message))
        .ToArray();

    [GeneratedRegex(@"\{([A-Za-z][A-Za-z0-9_.-]{0,127})(?::([^{}]{1,64}))?\}",
        RegexOptions.CultureInvariant)]
    private static partial Regex TokenRegex();
}
