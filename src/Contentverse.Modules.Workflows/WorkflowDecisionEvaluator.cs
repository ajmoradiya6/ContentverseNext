using System.Globalization;
using System.Text.Json;

namespace Contentverse.Modules.Workflows;

public static class WorkflowDecisionEvaluator
{
    public static WorkflowEdgeDefinition? Select(
        IReadOnlyList<WorkflowEdgeDefinition> edges,
        IReadOnlyDictionary<string, string?> context)
        => edges.FirstOrDefault(edge => Evaluate(edge.Condition, context))
           ?? edges.FirstOrDefault(edge => IsDefault(edge.Condition));

    public static bool Evaluate(string? expression, IReadOnlyDictionary<string, string?> context)
    {
        if (string.IsNullOrWhiteSpace(expression) || IsDefault(expression)) return false;
        var value = expression.Trim();
        if (value.StartsWith('{'))
        {
            try
            {
                using var document = JsonDocument.Parse(value);
                return EvaluateGroup(document.RootElement, context);
            }
            catch (JsonException)
            {
                return false;
            }
        }
        return EvaluateLegacy(value, context);
    }

    public static bool IsDefault(string? expression)
    {
        var value = expression?.Trim();
        if (string.Equals(value, "default", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "else", StringComparison.OrdinalIgnoreCase)) return true;
        if (string.IsNullOrWhiteSpace(value) || !value.StartsWith('{')) return false;
        try
        {
            using var document = JsonDocument.Parse(value);
            return document.RootElement.TryGetProperty("default", out var fallback) && fallback.ValueKind == JsonValueKind.True;
        }
        catch (JsonException) { return false; }
    }

    public static string Describe(string? expression)
    {
        if (IsDefault(expression)) return "Otherwise";
        if (string.IsNullOrWhiteSpace(expression) || !expression.TrimStart().StartsWith('{')) return expression?.Trim() ?? string.Empty;
        try
        {
            using var document = JsonDocument.Parse(expression);
            return DescribeGroup(document.RootElement);
        }
        catch (JsonException) { return expression.Trim(); }
    }

    public static bool IsValidStructuredCondition(string? expression)
    {
        if (string.IsNullOrWhiteSpace(expression) || !expression.TrimStart().StartsWith('{')) return true;
        try
        {
            using var document = JsonDocument.Parse(expression);
            var root = document.RootElement;
            if (root.TryGetProperty("default", out var fallback)) return fallback.ValueKind == JsonValueKind.True;
            return IsValidGroup(root);
        }
        catch (JsonException) { return false; }
    }

    private static bool IsValidGroup(JsonElement group)
    {
        if (group.ValueKind != JsonValueKind.Object) return false;
        var count = 0;
        if (group.TryGetProperty("rules", out var rules))
        {
            if (rules.ValueKind != JsonValueKind.Array) return false;
            foreach (var rule in rules.EnumerateArray())
            {
                count++;
                if (!rule.TryGetProperty("field", out var field) || string.IsNullOrWhiteSpace(field.GetString())
                    || !rule.TryGetProperty("operator", out var operation) || string.IsNullOrWhiteSpace(operation.GetString())) return false;
                if (rule.TryGetProperty("valueField", out var valueField)
                    && (valueField.ValueKind != JsonValueKind.String
                        || string.IsNullOrWhiteSpace(valueField.GetString())
                        || valueField.GetString()!.Length > 240)) return false;
            }
        }
        if (group.TryGetProperty("groups", out var groups))
        {
            if (groups.ValueKind != JsonValueKind.Array) return false;
            foreach (var child in groups.EnumerateArray()) { count++; if (!IsValidGroup(child)) return false; }
        }
        return count > 0;
    }

    private static bool EvaluateGroup(JsonElement group, IReadOnlyDictionary<string, string?> context)
    {
        if (group.TryGetProperty("default", out var fallback) && fallback.ValueKind == JsonValueKind.True) return false;
        var logic = group.TryGetProperty("logic", out var logicElement) ? logicElement.GetString() : "And";
        var results = new List<bool>();
        if (group.TryGetProperty("rules", out var rules) && rules.ValueKind == JsonValueKind.Array)
            results.AddRange(rules.EnumerateArray().Select(rule => EvaluateRule(rule, context)));
        if (group.TryGetProperty("groups", out var groups) && groups.ValueKind == JsonValueKind.Array)
            results.AddRange(groups.EnumerateArray().Select(child => EvaluateGroup(child, context)));
        if (results.Count == 0) return false;
        return string.Equals(logic, "Or", StringComparison.OrdinalIgnoreCase) ? results.Any(result => result) : results.All(result => result);
    }

    private static bool EvaluateRule(JsonElement rule, IReadOnlyDictionary<string, string?> context)
    {
        var field = rule.TryGetProperty("field", out var fieldElement) ? fieldElement.GetString()?.Trim() : null;
        var operation = rule.TryGetProperty("operator", out var operatorElement) ? operatorElement.GetString() : "Equals";
        if (string.IsNullOrWhiteSpace(field)) return false;
        var actual = ResolveContextValue(field, context);
        var usesExpectedField = rule.TryGetProperty("valueField", out var expectedFieldElement)
            && expectedFieldElement.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(expectedFieldElement.GetString());
        var expected = usesExpectedField
            ? ResolveContextValue(expectedFieldElement.GetString()!.Trim(), context)
            : rule.TryGetProperty("value", out var expectedElement) ? expectedElement.ToString() : null;
        if (usesExpectedField && (actual is null || expected is null)) return false;
        return Compare(actual, expected, operation ?? "Equals");
    }

    private static string? ResolveContextValue(
        string field, IReadOnlyDictionary<string, string?> context)
    {
        context.TryGetValue(field, out var value);
        if (value is null && field.StartsWith("metadata.", StringComparison.OrdinalIgnoreCase))
            context.TryGetValue(field[9..], out value);
        return value;
    }

    private static bool Compare(string? actual, string? expected, string operation)
    {
        return operation.ToLowerInvariant() switch
        {
            "isempty" => string.IsNullOrWhiteSpace(actual),
            "isnotempty" => !string.IsNullOrWhiteSpace(actual),
            "istrue" => bool.TryParse(actual, out var boolean) && boolean,
            "isfalse" => bool.TryParse(actual, out var boolean) && !boolean,
            "contains" => actual?.Contains(expected ?? string.Empty, StringComparison.OrdinalIgnoreCase) == true,
            "notcontains" => actual?.Contains(expected ?? string.Empty, StringComparison.OrdinalIgnoreCase) != true,
            "startswith" => actual?.StartsWith(expected ?? string.Empty, StringComparison.OrdinalIgnoreCase) == true,
            "endswith" => actual?.EndsWith(expected ?? string.Empty, StringComparison.OrdinalIgnoreCase) == true,
            "in" => (expected ?? string.Empty).Split(',').Any(item => string.Equals(item.Trim(), actual, StringComparison.OrdinalIgnoreCase)),
            "notin" => !(expected ?? string.Empty).Split(',').Any(item => string.Equals(item.Trim(), actual, StringComparison.OrdinalIgnoreCase)),
            _ => CompareOrdered(actual, expected, operation)
        };
    }

    private static bool CompareOrdered(string? actual, string? expected, string operation)
    {
        int comparison;
        if (decimal.TryParse(actual, NumberStyles.Any, CultureInfo.InvariantCulture, out var leftNumber)
            && decimal.TryParse(expected, NumberStyles.Any, CultureInfo.InvariantCulture, out var rightNumber))
            comparison = leftNumber.CompareTo(rightNumber);
        else if (DateTimeOffset.TryParse(actual, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var leftDate)
                 && DateTimeOffset.TryParse(expected, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var rightDate))
            comparison = leftDate.CompareTo(rightDate);
        else comparison = string.Compare(actual, expected, StringComparison.OrdinalIgnoreCase);
        return operation.ToLowerInvariant() switch
        {
            "notequals" => comparison != 0,
            "greaterthan" => comparison > 0,
            "greaterthanorequal" => comparison >= 0,
            "lessthan" => comparison < 0,
            "lessthanorequal" => comparison <= 0,
            _ => comparison == 0
        };
    }

    private static bool EvaluateLegacy(string value, IReadOnlyDictionary<string, string?> context)
    {
        foreach (var operation in new[] { ">=", "<=", "!=", "==", ">", "<", "=" })
        {
            var index = value.IndexOf(operation, StringComparison.Ordinal);
            if (index <= 0) continue;
            var key = value[..index].Trim();
            var expected = value[(index + operation.Length)..].Trim().Trim('\'', '"');
            context.TryGetValue(key, out var actual);
            return CompareOrdered(actual, expected, operation switch
            {
                "!=" => "NotEquals", ">" => "GreaterThan", "<" => "LessThan",
                ">=" => "GreaterThanOrEqual", "<=" => "LessThanOrEqual", _ => "Equals"
            });
        }
        return context.TryGetValue(value, out var booleanValue) && bool.TryParse(booleanValue, out var result) && result;
    }

    private static string DescribeGroup(JsonElement group)
    {
        var logic = group.TryGetProperty("logic", out var logicElement) ? logicElement.GetString() ?? "And" : "And";
        var parts = new List<string>();
        if (group.TryGetProperty("rules", out var rules) && rules.ValueKind == JsonValueKind.Array)
            foreach (var rule in rules.EnumerateArray())
            {
                var field = rule.TryGetProperty("field", out var fieldElement) ? fieldElement.GetString() : "field";
                var operation = rule.TryGetProperty("operator", out var operatorElement) ? operatorElement.GetString() : "Equals";
                var expected = rule.TryGetProperty("valueField", out var valueFieldElement)
                    && valueFieldElement.ValueKind == JsonValueKind.String
                        ? $"field {valueFieldElement.GetString()}"
                        : rule.TryGetProperty("value", out var valueElement) ? valueElement.ToString() : string.Empty;
                parts.Add(operation is "IsEmpty" or "IsNotEmpty" or "IsTrue" or "IsFalse"
                    ? $"{field} {SplitWords(operation)}" : $"{field} {OperatorLabel(operation)} {expected}");
            }
        if (group.TryGetProperty("groups", out var groups) && groups.ValueKind == JsonValueKind.Array)
            parts.AddRange(groups.EnumerateArray().Select(child => $"({DescribeGroup(child)})"));
        return string.Join($" {logic.ToUpperInvariant()} ", parts);
    }

    private static string OperatorLabel(string? operation) => operation switch
    {
        "NotEquals" => "is not", "GreaterThan" => ">", "GreaterThanOrEqual" => ">=",
        "LessThan" => "<", "LessThanOrEqual" => "<=", "NotContains" => "does not contain",
        "StartsWith" => "starts with", "EndsWith" => "ends with", "NotIn" => "is not in",
        "In" => "is in", "Contains" => "contains", _ => "is"
    };

    private static string SplitWords(string? value)
        => value switch { "IsEmpty" => "is empty", "IsNotEmpty" => "is not empty", "IsTrue" => "is true", "IsFalse" => "is false", _ => value ?? string.Empty };
}
