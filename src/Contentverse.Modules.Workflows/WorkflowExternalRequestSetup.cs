using System.Net.Mail;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Contentverse.Modules.Workflows;

public sealed record WorkflowExternalRecipient(
    [property: JsonRequired] string Source, string? Email, WorkflowRequirementField? Field);
public sealed record WorkflowExternalRequestPermissions(
    [property: JsonRequired] bool UpdateSelectedFields,
    [property: JsonRequired] bool UploadRequestedDocuments,
    [property: JsonRequired] bool AnswerSelectedQuestions,
    [property: JsonRequired] bool ConfirmSelectedInformation);
public sealed record WorkflowExternalExceptionOwner(
    [property: JsonRequired] string AssignmentMode,
    Guid? UserId, Guid? GroupId);
public sealed record WorkflowExternalRequestSetup(
    [property: JsonRequired] int Version,
    [property: JsonRequired] WorkflowExternalRecipient Recipient,
    [property: JsonRequired] IReadOnlyList<Guid> RequirementIds,
    [property: JsonRequired] WorkflowExternalRequestPermissions Permissions,
    string? Instructions,
    [property: JsonRequired] bool RemindersEnabled,
    [property: JsonRequired] int ReminderIntervalHours,
    [property: JsonRequired] int MaximumReminders,
    [property: JsonRequired] int DeadlineHours,
    [property: JsonRequired] WorkflowExternalExceptionOwner ExceptionOwner);


public static class WorkflowExternalRequestSetupPolicy
{
    public const string ConfigurationKey = "externalRequestSetupJson";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() }, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    public static bool IsConfigured(WorkflowNodeDefinition node) => node?.Configuration?.ContainsKey(ConfigurationKey) == true;
    public static bool TryRead(WorkflowNodeDefinition node, out WorkflowExternalRequestSetup? setup)
    {
        setup = null;
        if (node.Configuration is null || !node.Configuration.TryGetValue(ConfigurationKey,out var value) || string.IsNullOrEmpty(value) || value.Length > 32_768) return false;
        try { setup = JsonSerializer.Deserialize<WorkflowExternalRequestSetup>(value,Json); return setup is not null; }
        catch(JsonException) { return false; }
    }
    public static bool IsEmail(string? email) => !string.IsNullOrWhiteSpace(email) && email.Length <= 320
        && !email.Contains('\r') && !email.Contains('\n') && MailAddress.TryCreate(email,out var parsed)
        && parsed.Address == email && parsed.Host.Contains('.');
    public static bool Allows(WorkflowExternalRequestPermissions permissions, WorkflowRequirementKind kind) => kind switch
    {
        WorkflowRequirementKind.InformationUpdate => permissions.UpdateSelectedFields,
        WorkflowRequirementKind.Document => permissions.UploadRequestedDocuments,
        WorkflowRequirementKind.Answer => permissions.AnswerSelectedQuestions,
        WorkflowRequirementKind.Confirmation => permissions.ConfirmSelectedInformation,
        _ => false
    };
    public static IReadOnlyList<WorkflowValidationError> Validate(WorkflowGraphDefinition graph, WorkflowNodeDefinition node)
    {
        var path = $"graph.nodes[{node.NodeKey}].configuration.{ConfigurationKey}";
        var errors = new List<WorkflowValidationError>();
        void Error(string field,string message) => errors.Add(new("WorkflowExternalSetupInvalid",path+"."+field,message));
        if(node.NodeType != WorkflowNodeType.ExternalRequest)
            Error("nodeType","These settings belong on an External request step.");
        if(!TryRead(node,out var setup) || setup is null || setup.Version != 1 || setup.Recipient is null || setup.Permissions is null || setup.ExceptionOwner is null || setup.RequirementIds is null)
            return [new("WorkflowExternalSetupInvalid",path,"Complete the external request settings using the supported setup version.")];
        if(setup.Recipient.Source == "FixedEmail")
        {
            if(!IsEmail(setup.Recipient.Email)) Error("recipient.email","Enter one valid recipient email address.");
            if(setup.Recipient.Field is not null) Error("recipient.field","A fixed recipient must not also select a document field.");
        }
        else if(setup.Recipient.Source == "DocumentField")
        {
            if(setup.Recipient.Field is null || setup.Recipient.Field.DocumentTypeId == Guid.Empty || setup.Recipient.Field.FieldId == Guid.Empty)
                Error("recipient.field","Choose the Document Type email field that supplies the recipient for each document.");
            if(!string.IsNullOrWhiteSpace(setup.Recipient.Email)) Error("recipient.email","A document-field recipient must not also contain a fixed email address.");
        }
        else Error("recipient.source","Choose a fixed email address or a Document Type email field.");
        if(setup.RequirementIds.Count is 0 or > 25 || setup.RequirementIds.Distinct().Count()!=setup.RequirementIds.Count)
            Error("requirementIds","Select between one and 25 distinct requested items.");
        var items=(graph.Requirements?.Lists??[]).Where(l=>l is not null).SelectMany(l=>l.Items??[]).Where(i=>i is not null).GroupBy(i=>i.RequirementId).ToDictionary(g=>g.Key,g=>g.First());
        foreach(var id in setup.RequirementIds)
        {
            if(!items.TryGetValue(id,out var item)) {Error("requirementIds","A requested item is unavailable in this Workflow. Choose it again.");continue;}
            if(!Allows(setup.Permissions,item.Kind)) Error("permissions",$"Enable permission to fulfil '{item.Name}', or remove it from this request.");
            if(!WorkflowRequirementPolicy.HasBinding(graph,node.NodeId,id,WorkflowRequirementBindingPurpose.Fulfil))
                Error("requirementIds",$"Connect '{item.Name}' to this external request as its collection step.");
        }
        if(WorkflowRequirementPolicy.Selected(graph,node.NodeId,WorkflowRequirementBindingPurpose.Fulfil).Any(id=>!setup.RequirementIds.Contains(id)))
            Error("requirementIds","This node has a collection binding that is not selected in its request settings.");
        if(setup.Instructions?.Length>2000) Error("instructions","Keep request instructions within 2,000 characters.");
        if(setup.DeadlineHours is < 1 or > 2160) Error("deadlineHours","Choose a response deadline between one hour and 90 days.");
        if(setup.ReminderIntervalHours is < 1 or > 2160) Error("reminderIntervalHours","Choose a reminder interval between one hour and 90 days.");
        if(setup.RemindersEnabled && (setup.MaximumReminders is < 1 or > 20 || setup.ReminderIntervalHours < 1 || setup.ReminderIntervalHours >= setup.DeadlineHours))
            Error("reminders","Choose one to 20 reminders and an interval shorter than the response deadline.");
        if(!setup.RemindersEnabled && setup.MaximumReminders!=0) Error("maximumReminders","Disabled reminders must have a zero reminder limit.");
        if(setup.ExceptionOwner.AssignmentMode == "Users")
        { if(setup.ExceptionOwner.UserId is null || setup.ExceptionOwner.UserId==Guid.Empty || setup.ExceptionOwner.GroupId is not null) Error("exceptionOwner","Choose one internal user to notify when this request cannot continue."); }
        else if(setup.ExceptionOwner.AssignmentMode == "Group")
        { if(setup.ExceptionOwner.GroupId is null || setup.ExceptionOwner.GroupId==Guid.Empty || setup.ExceptionOwner.UserId is not null) Error("exceptionOwner","Choose an internal group to notify when this request cannot continue."); }
        else Error("exceptionOwner","Choose an internal user or group to handle problems.");
        return errors;
    }
}
