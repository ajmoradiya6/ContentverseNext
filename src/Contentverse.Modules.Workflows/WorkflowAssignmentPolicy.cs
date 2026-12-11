using System.Globalization;

namespace Contentverse.Modules.Workflows;

public static class WorkflowAssignmentPolicy
{
    public static int RequiredCompletions(string completionRule, int participantCount,
        string? minimumCompletions, string? requiredPercentage)
    {
        if (participantCount < 1) return 0;
        if (completionRule == "Everyone" || completionRule == "Sequential") return participantCount;
        if (completionRule == "Minimum"
            && int.TryParse(minimumCompletions, NumberStyles.Integer, CultureInfo.InvariantCulture, out var minimum))
            return Math.Clamp(minimum, 1, participantCount);
        if (completionRule == "Percentage"
            && decimal.TryParse(requiredPercentage, NumberStyles.Number, CultureInfo.InvariantCulture, out var percentage))
            return Math.Clamp((int)Math.Ceiling(participantCount * percentage / 100m), 1, participantCount);
        return 1;
    }

    public static string Describe(string subjectName, string completionRule,
        string? minimumCompletions = null, string? requiredPercentage = null) => completionRule switch
    {
        "Everyone" => $"Everyone in {subjectName} must complete this action.",
        "Minimum" => $"At least {minimumCompletions ?? "1"} people in {subjectName} must complete this action.",
        "Percentage" => $"At least {requiredPercentage ?? "100"}% of {subjectName} must complete this action.",
        "Sequential" => $"Members of {subjectName} complete this action in the configured order.",
        _ => $"Anyone in {subjectName} can complete this action."
    };
}
