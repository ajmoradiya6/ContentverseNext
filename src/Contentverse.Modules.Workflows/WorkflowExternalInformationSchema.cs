using System.Globalization;
using System.Text.Json;

namespace Contentverse.Modules.Workflows;

public sealed record WorkflowExternalInformationFieldDefinition(
    string Key,
    string Label,
    string FieldType,
    bool Required,
    int MaximumLength,
    string TargetFieldKey);

public sealed record WorkflowExternalInformationField(
    string Key,
    string Label,
    string FieldType,
    bool Required,
    int MaximumLength);

public static class WorkflowExternalInformationSchema
{
    private static readonly HashSet<string> FieldTypes = new(StringComparer.Ordinal)
        { "Text", "Email", "Number", "Date", "Boolean" };

    public static IReadOnlyList<string> Validate(string? json) =>
        TryParse(json, out _, out var errors) ? [] : errors;

    public static bool TryParse(
        string? json,
        out IReadOnlyList<WorkflowExternalInformationFieldDefinition> fields,
        out IReadOnlyList<string> errors)
    {
        var parsed = new List<WorkflowExternalInformationFieldDefinition>();
        var failures = new List<string>();
        fields = parsed;
        errors = failures;
        if (string.IsNullOrWhiteSpace(json))
        {
            failures.Add("Configure at least one information field.");
            return false;
        }
        try
        {
            if (json.Length > 16_384) throw new JsonException();
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("fields", out var configured)
                || configured.ValueKind != JsonValueKind.Array)
                throw new JsonException();
            var values = configured.EnumerateArray().Take(26).ToArray();
            if (values.Length is 0 or > 25)
                failures.Add("Configure between one and twenty-five information fields.");
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var value in values.Take(25))
            {
                if (value.ValueKind != JsonValueKind.Object)
                {
                    failures.Add("Each information field must be a JSON object.");
                    continue;
                }
                var key = Text(value, "key");
                var label = Text(value, "label");
                var type = Text(value, "type") ?? "Text";
                var target = Text(value, "targetFieldKey");
                var failureCount = failures.Count;
                var required = value.TryGetProperty("required", out var requiredValue)
                    && requiredValue.ValueKind == JsonValueKind.True;
                if (value.TryGetProperty("required", out requiredValue)
                    && requiredValue.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    failures.Add("Information field required flags must be Boolean values.");
                var maximum = value.TryGetProperty("maximumLength", out var maximumValue)
                    && maximumValue.TryGetInt32(out var configuredMaximum)
                    ? configuredMaximum : type == "Text" ? 1_000 : 320;
                if (value.TryGetProperty("maximumLength", out maximumValue)
                    && !maximumValue.TryGetInt32(out _))
                    failures.Add("Information field maximum lengths must be whole numbers.");
                if (!SafeKey(key, 80) || !keys.Add(key!))
                    failures.Add("Information field keys must be unique bounded codes.");
                if (string.IsNullOrWhiteSpace(label) || label.Length > 160)
                    failures.Add("Information field labels must contain 1-160 characters.");
                if (!FieldTypes.Contains(type))
                    failures.Add("Information field types must be Text, Email, Number, Date, or Boolean.");
                if (!SafeKey(target, 120))
                    failures.Add("Every information field requires a bounded target Document field key.");
                else if (!targets.Add(target!))
                    failures.Add("Information fields must map to unique target Document field keys.");
                if (maximum is < 1 or > 4_000)
                    failures.Add("Information field maximum lengths must be between 1 and 4,000 characters.");
                if (failures.Count == failureCount)
                    parsed.Add(new(key!, label ?? string.Empty, type, required, maximum,
                        target ?? string.Empty));
            }
        }
        catch (JsonException)
        {
            failures.Add("Information fields must be a JSON object no larger than 16 KB with a fields array.");
        }
        return failures.Count == 0;
    }

    public static IReadOnlyDictionary<string, object?> ValidateSubmission(
        IReadOnlyList<WorkflowExternalInformationFieldDefinition> fields,
        IReadOnlyDictionary<string, string?>? values)
    {
        values ??= new Dictionary<string, string?>();
        if (values.Count > fields.Count || values.Keys.Any(key =>
                fields.All(field => !string.Equals(field.Key, key, StringComparison.OrdinalIgnoreCase))))
            throw new UnifiedDocumentWorkflowValidationException(
                "The information response contains an unknown field.");
        var suppliedValues = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var supplied in values)
            if (!suppliedValues.TryAdd(supplied.Key, supplied.Value))
                throw new UnifiedDocumentWorkflowValidationException(
                    "The information response contains a duplicate field.");
        var result = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var field in fields)
        {
            suppliedValues.TryGetValue(field.Key, out var supplied);
            var value = supplied?.Trim();
            if (field.Required && string.IsNullOrWhiteSpace(value))
                throw new UnifiedDocumentWorkflowValidationException(
                    $"A value is required for '{field.Label}'.");
            if (string.IsNullOrWhiteSpace(value))
            {
                result[field.Key] = null;
                continue;
            }
            if (value.Length > field.MaximumLength)
                throw new UnifiedDocumentWorkflowValidationException(
                    $"The value for '{field.Label}' is too long.");
            result[field.Key] = field.FieldType switch
            {
                "Email" when value.Length <= 320 && value.Contains('@') => value,
                "Email" => throw new UnifiedDocumentWorkflowValidationException(
                    $"Enter a valid email address for '{field.Label}'."),
                "Number" when decimal.TryParse(value, NumberStyles.Number,
                    CultureInfo.InvariantCulture, out var number) => number,
                "Number" => throw new UnifiedDocumentWorkflowValidationException(
                    $"Enter a valid number for '{field.Label}'."),
                "Date" when DateOnly.TryParseExact(value, "yyyy-MM-dd",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) => date.ToString("yyyy-MM-dd"),
                "Date" => throw new UnifiedDocumentWorkflowValidationException(
                    $"Enter a valid date for '{field.Label}'."),
                "Boolean" when bool.TryParse(value, out var boolean) => boolean,
                "Boolean" => throw new UnifiedDocumentWorkflowValidationException(
                    $"Choose true or false for '{field.Label}'."),
                _ => value
            };
        }
        return result;
    }

    private static string? Text(JsonElement value, string key) =>
        value.TryGetProperty(key, out var found) && found.ValueKind == JsonValueKind.String
            ? found.GetString()?.Trim() : null;

    private static bool SafeKey(string? value, int maximum) => value is { Length: > 0 }
        && value.Length <= maximum && char.IsLetter(value[0])
        && value.All(character => char.IsLetterOrDigit(character)
            || character is '_' or '-' or '.');
}
