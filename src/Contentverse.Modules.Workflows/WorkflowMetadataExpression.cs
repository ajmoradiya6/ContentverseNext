using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Contentverse.Modules.Workflows;

/// <summary>
/// Evaluates a deliberately small deterministic decimal expression language used by
/// the common Set Metadata node. Expressions are persisted inside immutable Workflow
/// versions; they cannot execute code, call external services, or read undeclared data.
/// </summary>
public static partial class WorkflowMetadataExpression
{
    private const int MaximumUtf8Bytes = 8_192;
    private const int MaximumDepth = 8;
    private const int MaximumOperands = 10;
    private const decimal MaximumMagnitude = 1_000_000_000_000m;

    [GeneratedRegex("^[a-z][a-z0-9_]{0,79}$", RegexOptions.CultureInvariant)]
    private static partial Regex FieldKeyPattern();

    public static IReadOnlySet<string> ReferencedFields(string expressionJson)
    {
        using var document = Parse(expressionJson);
        var references = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Validate(document.RootElement, references, 1);
        return references;
    }

    public static string Evaluate(
        string expressionJson,
        IReadOnlyDictionary<string, string?> metadata)
    {
        using var document = Parse(expressionJson);
        var references = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Validate(document.RootElement, references, 1);
        try
        {
            var result = Evaluate(document.RootElement, metadata, 1);
            if (decimal.Abs(result) > MaximumMagnitude)
                throw new WorkflowMetadataExpressionException(
                    $"Calculated values must remain between {-MaximumMagnitude} and {MaximumMagnitude}.");
            return result.ToString(CultureInfo.InvariantCulture);
        }
        catch (OverflowException exception)
        {
            throw new WorkflowMetadataExpressionException(
                "The metadata calculation exceeded the supported decimal range.", exception);
        }
    }

    private static JsonDocument Parse(string expressionJson)
    {
        if (string.IsNullOrWhiteSpace(expressionJson))
            throw new WorkflowMetadataExpressionException("A metadata expression is required.");
        if (Encoding.UTF8.GetByteCount(expressionJson) > MaximumUtf8Bytes)
            throw new WorkflowMetadataExpressionException(
                $"Metadata expressions cannot exceed {MaximumUtf8Bytes} UTF-8 bytes.");
        try
        {
            return JsonDocument.Parse(expressionJson, new JsonDocumentOptions
            {
                MaxDepth = MaximumDepth,
                CommentHandling = JsonCommentHandling.Disallow,
                AllowTrailingCommas = false
            });
        }
        catch (JsonException exception)
        {
            throw new WorkflowMetadataExpressionException(
                "The metadata expression is not valid bounded JSON.", exception);
        }
    }

    private static void Validate(JsonElement element, ISet<string> references, int depth)
    {
        if (depth > MaximumDepth || element.ValueKind != JsonValueKind.Object)
            throw new WorkflowMetadataExpressionException(
                "Every metadata expression must be a bounded JSON object.");
        var properties = element.EnumerateObject().ToArray();
        if (properties.Length == 1 && element.TryGetProperty("field", out var field))
        {
            if (field.ValueKind != JsonValueKind.String
                || field.GetString()?.Trim() is not { } key
                || !FieldKeyPattern().IsMatch(key))
                throw new WorkflowMetadataExpressionException(
                    "Expression field references must use stable Document Type field keys.");
            references.Add(key);
            return;
        }
        if (properties.Length == 1 && element.TryGetProperty("value", out var value))
        {
            _ = ReadDecimal(value);
            return;
        }
        if (properties.Length != 2
            || !element.TryGetProperty("operator", out var operationElement)
            || operationElement.ValueKind != JsonValueKind.String
            || !element.TryGetProperty("operands", out var operands)
            || operands.ValueKind != JsonValueKind.Array)
            throw new WorkflowMetadataExpressionException(
                "Use a field, decimal value, or an operator with operands.");
        var operation = operationElement.GetString();
        if (operation is not ("Add" or "Subtract" or "Minimum" or "Maximum"))
            throw new WorkflowMetadataExpressionException(
                "Metadata expression operators are Add, Subtract, Minimum, and Maximum.");
        var values = operands.EnumerateArray().ToArray();
        var minimum = operation == "Subtract" ? 2 : 1;
        var maximum = operation == "Subtract" ? 2 : MaximumOperands;
        if (values.Length < minimum || values.Length > maximum)
            throw new WorkflowMetadataExpressionException(
                $"Operator {operation} requires {minimum}{(minimum == maximum ? string.Empty : $" to {maximum}")} operands.");
        foreach (var operand in values) Validate(operand, references, depth + 1);
    }

    private static decimal Evaluate(
        JsonElement element,
        IReadOnlyDictionary<string, string?> metadata,
        int depth)
    {
        if (depth > MaximumDepth)
            throw new WorkflowMetadataExpressionException("The metadata expression is too deeply nested.");
        if (element.TryGetProperty("field", out var field))
        {
            var key = field.GetString()!.Trim();
            if (!metadata.TryGetValue(key, out var raw) || string.IsNullOrWhiteSpace(raw))
                throw new WorkflowMetadataExpressionException(
                    $"Metadata field '{key}' does not contain a decimal value.");
            if (!decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
                throw new WorkflowMetadataExpressionException(
                    $"Metadata field '{key}' does not contain a valid invariant decimal value.");
            return Bounded(parsed);
        }
        if (element.TryGetProperty("value", out var value)) return ReadDecimal(value);

        var operation = element.GetProperty("operator").GetString()!;
        var operands = element.GetProperty("operands").EnumerateArray()
            .Select(value => Evaluate(value, metadata, depth + 1)).ToArray();
        return Bounded(operation switch
        {
            "Add" => operands.Aggregate(0m, (total, value) => checked(total + value)),
            "Subtract" => checked(operands[0] - operands[1]),
            "Minimum" => operands.Min(),
            "Maximum" => operands.Max(),
            _ => throw new WorkflowMetadataExpressionException(
                $"Metadata expression operator '{operation}' is unsupported.")
        });
    }

    private static decimal ReadDecimal(JsonElement element)
    {
        decimal value;
        if (element.ValueKind == JsonValueKind.Number && element.TryGetDecimal(out value))
            return Bounded(value);
        if (element.ValueKind == JsonValueKind.String
            && decimal.TryParse(element.GetString(), NumberStyles.Number,
                CultureInfo.InvariantCulture, out value))
            return Bounded(value);
        throw new WorkflowMetadataExpressionException(
            "Expression constants must be invariant decimal numbers.");
    }

    private static decimal Bounded(decimal value)
    {
        if (decimal.Abs(value) > MaximumMagnitude)
            throw new WorkflowMetadataExpressionException(
                $"Expression values must remain between {-MaximumMagnitude} and {MaximumMagnitude}.");
        return value;
    }
}

public sealed class WorkflowMetadataExpressionException : ArgumentException
{
    public WorkflowMetadataExpressionException(string message) : base(message) { }
    public WorkflowMetadataExpressionException(string message, Exception innerException)
        : base(message, innerException) { }
}
