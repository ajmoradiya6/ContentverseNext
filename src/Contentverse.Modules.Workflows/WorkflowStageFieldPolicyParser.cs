using System.Text.Json;
using System.Text.RegularExpressions;

namespace Contentverse.Modules.Workflows;

public static class WorkflowStageFieldPolicyParser
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly Regex FieldKeyPattern = new("^[a-z][a-z0-9_]{0,79}$", RegexOptions.CultureInvariant);

    public static IReadOnlyList<WorkflowStageFieldPolicy> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        StagePolicyJson[] values;
        try
        {
            values = JsonSerializer.Deserialize<StagePolicyJson[]>(json, JsonOptions)
                ?? throw new WorkflowStagePolicyException("Stage field policies must be a JSON array.");
        }
        catch (JsonException exception)
        {
            throw new WorkflowStagePolicyException("Stage field policies are not valid JSON.", exception);
        }
        if (values.Length > 200)
            throw new WorkflowStagePolicyException("A workflow stage cannot define more than 200 field policies.");
        var result = new List<WorkflowStageFieldPolicy>(values.Length);
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var value in values)
        {
            var key = value.FieldKey?.Trim() ?? string.Empty;
            if (!FieldKeyPattern.IsMatch(key))
                throw new WorkflowStagePolicyException($"Stage field key '{key}' is invalid.");
            if (!keys.Add(key))
                throw new WorkflowStagePolicyException($"Stage field key '{key}' is configured more than once.");
            if (value.Required && !value.Visible)
                throw new WorkflowStagePolicyException($"Required field '{key}' must be visible.");
            if (value.DefaultValue?.Length > 4000)
                throw new WorkflowStagePolicyException($"Default value for '{key}' exceeds 4000 characters.");
            if (value.ValidationMessage?.Length > 500)
                throw new WorkflowStagePolicyException($"Validation message for '{key}' exceeds 500 characters.");
            var roles = (value.AllowedRoles ?? []).Select(role => role.Trim()).Where(role => role.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (roles.Length > 20 || roles.Any(role => role.Length > 120))
                throw new WorkflowStagePolicyException($"Role restrictions for '{key}' are invalid.");
            if (!string.IsNullOrWhiteSpace(value.ValidationPattern))
            {
                if (value.ValidationPattern.Length > 500)
                    throw new WorkflowStagePolicyException($"Validation pattern for '{key}' is too long.");
                try { _ = new Regex(value.ValidationPattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)); }
                catch (ArgumentException exception)
                {
                    throw new WorkflowStagePolicyException($"Validation pattern for '{key}' is invalid.", exception);
                }
            }
            result.Add(new(key, value.Visible, value.Required, value.Editable, value.DefaultValue,
                roles, value.ValidationPattern, value.ValidationMessage?.Trim()));
        }
        return result;
    }

    private sealed record StagePolicyJson(string? FieldKey, bool Visible = true, bool Required = false,
        bool Editable = true, string? DefaultValue = null, IReadOnlyList<string>? AllowedRoles = null,
        string? ValidationPattern = null, string? ValidationMessage = null);
}

public sealed class WorkflowStagePolicyException : ArgumentException
{
    public WorkflowStagePolicyException(string message) : base(message) { }
    public WorkflowStagePolicyException(string message, Exception innerException) : base(message, innerException) { }
}
