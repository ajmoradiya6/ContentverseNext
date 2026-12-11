namespace Contentverse.Modules.Workflows.Tests;

public sealed class WorkflowConfiguredExternalRequestTests
{
    [Theory]
    [InlineData(WorkflowRequirementKind.Answer)]
    [InlineData(WorkflowRequirementKind.Confirmation)]
    public void Selected_actions_require_explicit_permission_and_bounded_values(WorkflowRequirementKind kind)
    {
        var id=Guid.NewGuid();var payload=new WorkflowConfiguredExternalPayload(1,1,"request",null,
            [new(id,"Confirm details",kind,true,WorkflowRequirementCompletion.Submitted)],new(false,false,true,true),new Dictionary<Guid,Guid>(),[]);
        Assert.Throws<UnifiedDocumentWorkflowValidationException>(()=>WorkflowConfiguredExternalRequest.ValidateValues(payload,new Dictionary<string,string?>{{"unselected","value"}}));
        Assert.Throws<UnifiedDocumentWorkflowValidationException>(()=>WorkflowConfiguredExternalRequest.ValidateValues(payload,null));
        Assert.Throws<UnifiedDocumentWorkflowValidationException>(()=>WorkflowConfiguredExternalRequest.ValidateValues(payload,new Dictionary<string,string?>{{id.ToString("N"),new string('x',4001)}}));
        var values=new Dictionary<string,string?>{{id.ToString("N"),"true"}};
        Assert.Equal("true",WorkflowConfiguredExternalRequest.ValidateValues(payload,values)[id.ToString("N")]);
        Assert.Throws<UnifiedDocumentWorkflowValidationException>(()=>WorkflowConfiguredExternalRequest.ValidateValues(payload with {Permissions=new(false,false,false,false)},values));
        if(kind==WorkflowRequirementKind.Confirmation)Assert.Throws<UnifiedDocumentWorkflowValidationException>(()=>WorkflowConfiguredExternalRequest.ValidateValues(payload,new Dictionary<string,string?>{{id.ToString("N"),"false"}}));
    }

    [Fact]
    public void Server_snapshots_are_versioned_and_cannot_be_injected_by_legacy_request_creation()
    {
        Assert.Null(WorkflowConfiguredExternalRequest.Read("{}"));
        Assert.Throws<UnifiedDocumentWorkflowValidationException>(()=>WorkflowConfiguredExternalRequest.Read("{\"setupVersion\":2}"));
        var command=new CreateWorkflowExternalRequestCommand("tenant",Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),null,
            WorkflowExternalRequestKind.Information,WorkflowCommunicationChannel.Email,"ProvideInformation","{}",0,0,null,DateTimeOffset.UtcNow.AddDays(3),null,"request-key","tester");
        UnifiedDocumentWorkflowValidator.EnsureValid(command);
        foreach(var key in new[]{"setupVersion","SetupVersion"})
            Assert.Throws<UnifiedDocumentWorkflowValidationException>(()=>UnifiedDocumentWorkflowValidator.EnsureValid(command with {RequestPayloadJson="{\""+key+"\":1}"}));
    }
}
