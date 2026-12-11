using System.Text.Json;

namespace Contentverse.Modules.Forms;

public sealed record FormElementRuntimeState(bool Visible, bool Enabled, bool Required);

public static class FormRuleEvaluator
{
    public static IReadOnlyDictionary<string, FormElementRuntimeState> Evaluate(
        JsonElement definition,
        JsonElement responses)
    {
        FormSchemaRegistry.EnsureValid(definition);
        if (responses.ValueKind != JsonValueKind.Object)
            throw new FormValidationException("ResponsesObjectRequired", "Preview responses must be a JSON object.");

        var states = new Dictionary<string, FormElementRuntimeState>(StringComparer.OrdinalIgnoreCase);
        foreach (var page in definition.GetProperty("pages").EnumerateArray())
        foreach (var element in page.GetProperty("elements").EnumerateArray())
        {
            var key = element.GetProperty("elementKey").GetString()!;
            var required = element.TryGetProperty("required", out var value) && value.ValueKind == JsonValueKind.True;
            states[key] = new(true, true, required);
        }

        foreach (var rule in definition.GetProperty("rules").EnumerateArray())
        {
            var conditions = rule.GetProperty("conditions").EnumerateArray()
                .Select(condition => Matches(condition, responses)).ToArray();
            var applies = rule.GetProperty("combinator").GetString() == "And"
                ? conditions.All(value => value)
                : conditions.Any(value => value);
            var target = rule.GetProperty("targetElementKey").GetString()!;
            var state = states[target];
            states[target] = rule.GetProperty("effect").GetString() switch
            {
                "Show" => state with { Visible = applies },
                "Hide" => state with { Visible = !applies },
                "Enable" => state with { Enabled = applies },
                "Disable" => state with { Enabled = !applies },
                "Required" => state with { Required = applies },
                "Optional" => state with { Required = !applies },
                _ => state
            };
        }
        return states;
    }

    private static bool Matches(JsonElement condition, JsonElement responses)
    {
        var key = condition.GetProperty("sourceElementKey").GetString()!;
        var hasActual = responses.TryGetProperty(key, out var actual);
        var empty = !hasActual || actual.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
            || actual.ValueKind == JsonValueKind.String && string.IsNullOrEmpty(actual.GetString())
            || actual.ValueKind == JsonValueKind.Array && actual.GetArrayLength() == 0;
        var op = condition.GetProperty("operator").GetString();
        if (op == "IsEmpty") return empty;
        if (op == "IsNotEmpty") return !empty;
        var expected = condition.TryGetProperty("value", out var expectedValue) ? Scalar(expectedValue) : string.Empty;
        var actualText = hasActual ? Scalar(actual) : string.Empty;
        return op switch
        {
            "NotEquals" => !string.Equals(actualText, expected, StringComparison.OrdinalIgnoreCase),
            "Contains" => actualText.Contains(expected, StringComparison.OrdinalIgnoreCase),
            _ => string.Equals(actualText, expected, StringComparison.OrdinalIgnoreCase)
        };
    }

    private static string Scalar(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString() ?? string.Empty,
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.Null or JsonValueKind.Undefined => string.Empty,
        _ => value.GetRawText()
    };
}
