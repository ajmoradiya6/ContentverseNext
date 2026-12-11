namespace Contentverse.Modules.Workflows;

/// <summary>Execution outcome, not provider-specific business approval or payment settlement.</summary>
public static class WorkflowIntegrationResultPolicy
{
    public static string Classify(string? status,string? stopCode,string? confirmation) =>
        status is null ? "NotStarted" :
        stopCode=="WorkflowRepeatResultUnknown" ? confirmation is "Succeeded" or "NotPerformed" ? confirmation : "Unknown" :
        stopCode=="WorkflowRepeatStopped" ? "NotPerformed" :
        status=="Succeeded" ? "Succeeded" :
        status is "Pending" or "Processing" or "AwaitingCallback" or "RetryScheduled" ? "Pending" : "Unknown";

    public static bool CanEvaluate(string result) => result is "NotStarted" or "Succeeded" or "NotPerformed";
}
