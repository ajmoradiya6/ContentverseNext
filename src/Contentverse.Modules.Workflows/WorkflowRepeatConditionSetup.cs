using System.Text.Json;
using System.Text.Json.Serialization;

namespace Contentverse.Modules.Workflows;

public sealed record WorkflowRepeatConditionSetup(
    [property: JsonRequired] int Version,
    [property: JsonRequired] string Kind,
    Guid? ApprovalNodeId = null,
    WorkflowRequirementField? Field = null,
    string? Operator = null,
    string? Value = null,
    Guid? IntegrationNodeId = null);

/// <summary>V1 authoring presets compile to the existing governed condition evaluator.</summary>
public static class WorkflowRepeatConditionPolicy
{
    public const string Key = "repeatConditionSetupJson";
    public const string FieldValue = "repeat.selectedField";
    public const string ApprovalOutcome = "repeat.selectedApproval";
    public const string IntegrationOutcome = "repeat.selectedIntegration";
    public const string Now = "repeat.currentTime";
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public static bool TryRead(WorkflowNodeDefinition node, out WorkflowRepeatConditionSetup? setup)
    {
        setup = null;
        if (!node.Configuration.TryGetValue(Key, out var json)) return false;
        try { setup = JsonSerializer.Deserialize<WorkflowRepeatConditionSetup>(json, Json); }
        catch (JsonException) { return false; }
        return setup is { Version: 1 } && setup.Kind is "Requirements" or "Approval" or "IndexField" or "Date"
            || setup is { Version: 2 or 3, Kind: "IntegrationResult" };
    }
    public static string Compile(WorkflowRepeatConditionSetup setup)
    {
        var rules = new List<Dictionary<string,string>>();
        void Rule(string field, string operation, string? value = null, string? valueField = null)
        {
            var rule = new Dictionary<string,string> { ["field"]=field, ["operator"]=operation };
            if(value is not null)rule["value"]=value;
            if(valueField is not null)rule["valueField"]=valueField;
            rules.Add(rule);
        }
        switch(setup.Kind)
        {
            case "Requirements": Rule("requirements.complete","Equals","true"); break;
            case "Approval": Rule(ApprovalOutcome,"IsNotEmpty"); Rule(ApprovalOutcome,"Equals",setup.Value); break;
            case "IntegrationResult": Rule(IntegrationOutcome,"IsNotEmpty"); Rule(IntegrationOutcome,"Equals",setup.Value); break;
            case "IndexField":
                if(setup.Operator is not ("IsEmpty" or "IsNotEmpty")) Rule(FieldValue,"IsNotEmpty");
                Rule(FieldValue,setup.Operator ?? "IsNotEmpty",setup.Operator is "IsEmpty" or "IsNotEmpty" ? null : setup.Value); break;
            case "Date":
                Rule(FieldValue,"IsNotEmpty");
                Rule(FieldValue,setup.Operator == "AfterNow" ? "GreaterThan" : "LessThanOrEqual", valueField: Now); break;
        }
        return JsonSerializer.Serialize(new { version=1, logic="And", rules, groups=Array.Empty<object>() },Json);
    }
    public static IReadOnlyList<WorkflowValidationError> Validate(WorkflowGraphDefinition graph)
    {
        var errors=new List<WorkflowValidationError>(WorkflowBusinessResultPolicy.Validate(graph));
        errors.AddRange(WorkflowIntegrationRepeatPolicy.Validate(graph));
        foreach(var node in graph.Nodes.Where(n=>n.Configuration.ContainsKey(Key)))
        {
            var path=$"graph.nodes[{node.NodeKey}].configuration.{Key}";
            void Error(string setting,string message)=>errors.Add(new("RepeatConditionSetupInvalid",path+setting,message));
            if(node.NodeType != WorkflowNodeType.RepeatUntil || !TryRead(node,out var setup))
            { Error("", "Choose a supported condition preset. The saved configuration has been preserved."); continue; }
            if(setup!.Kind=="Requirements")
            {
                var selected=WorkflowRequirementPolicy.Selected(graph,node.NodeId,WorkflowRequirementBindingPurpose.Check);
                if(selected.Count==0)Error(".kind","Choose at least one requirement list containing required items to check.");
            }
            else if(graph.Requirements?.Bindings.Any(b=>b.NodeId==node.NodeId && b.Purpose==WorkflowRequirementBindingPurpose.Check)==true)
                Error(".kind","This condition still checks requirements. Choose one source for the condition before continuing.");
            if(setup.Kind=="Approval" && (!graph.Nodes.Any(n=>n.NodeId==setup.ApprovalNodeId && n.NodeType==WorkflowNodeType.Approval)
                || setup.Value is not ("Approved" or "Rejected" or "ChangesRequested")))
                Error(".approvalNodeId","Choose the approval step and the decision that should count as Yes.");
            if(setup.Kind=="IntegrationResult" && (!graph.Nodes.Any(n=>n.NodeId==setup.IntegrationNodeId
                && n.NodeType is WorkflowNodeType.IntegrationAction or WorkflowNodeType.WebhookApiCall)
                || (setup.Version == 3 ? setup.Value is not ("BusinessAccepted" or "BusinessRejected") : setup.Value is not ("Succeeded" or "NotPerformed"))))
                Error(".integrationNodeId","Choose an integration step and a confirmed final result. Pending or unknown results cannot start another attempt.");
            if(setup.Kind=="IntegrationResult") {
                if (setup.Version == 3 && !graph.Nodes.Any(n => n.NodeId == setup.IntegrationNodeId
                    && WorkflowBusinessResultPolicy.TryRead(n.Configuration.GetValueOrDefault(WorkflowBusinessResultPolicy.Key), out _)))
                    Error(".integrationNodeId", "Configure business result mapping on the selected integration step first.");
                if(!WorkflowAutomaticDeadlinePolicy.Enabled(node)) Error(".kind","Enable automatic deadline safety before using an integration result.");
                var recovery=graph.Edges.FirstOrDefault(e=>e.SourceNodeId==node.NodeId && e.Label=="NeedsAttention");
                if(!graph.Nodes.Any(n=>n.NodeId==recovery?.TargetNodeId && n.NodeType is WorkflowNodeType.HumanTask or WorkflowNodeType.Approval))
                    Error(".kind","Connect Something went wrong directly to Internal work so an uncertain result can be checked.");
                if(graph.Nodes.Any(n=>n.NodeType is WorkflowNodeType.ParallelSplit or WorkflowNodeType.ParallelJoin))
                    Error(".kind","Integration-result conditions currently support sequential workflows. Keep parallel result checks as drafts.");
            }
            if(setup.Kind is "IndexField" or "Date")
            {
                if(setup.Field is null || setup.Field.DocumentTypeId==Guid.Empty || setup.Field.FieldId==Guid.Empty)
                    Error(".field","Choose the Document Type and index field to check.");
                if(setup.Kind=="Date" && setup.Operator is not ("OnOrBeforeNow" or "AfterNow"))
                    Error(".operator","Choose whether the date has arrived or is still in the future.");
                if(setup.Kind=="IndexField" && (setup.Operator is not ("IsEmpty" or "IsNotEmpty" or "Equals" or "NotEquals" or "GreaterThan" or "LessThan" or "Contains")
                    || setup.Operator is not ("IsEmpty" or "IsNotEmpty") && string.IsNullOrWhiteSpace(setup.Value)))
                    Error(".value","Choose a supported comparison and the value to compare with.");
                if(setup.Value?.Length>2000) Error(".value","Keep the comparison value to 2,000 characters or fewer.");
            }
            try
            {
                using var compiled = JsonDocument.Parse(Compile(setup));
                using var stored = JsonDocument.Parse(node.Configuration.GetValueOrDefault("successCondition") ?? "{}");
                if(!JsonElement.DeepEquals(compiled.RootElement, stored.RootElement))
                    Error(".kind","The preset and its underlying condition differ. Reapply the preset or choose Advanced condition.");
            }
            catch(JsonException) { Error(".kind","Reapply this preset to restore its governed condition."); }
        }
        return errors;
    }
}
