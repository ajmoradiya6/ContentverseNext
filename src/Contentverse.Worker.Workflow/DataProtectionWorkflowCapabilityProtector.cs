using Contentverse.Modules.Workflows;
using Microsoft.AspNetCore.DataProtection;

namespace Contentverse.Worker.Workflow;

internal sealed class DataProtectionWorkflowCapabilityProtector(IDataProtectionProvider provider)
    : IWorkflowCapabilityProtector
{
    private const string Purpose = "ContentverseNext.Workflow.ExternalCapability.v1";
    public string Protect(string tenantId, Guid externalRequestId, string capabilityToken)
        => For(tenantId, externalRequestId).Protect(capabilityToken);
    public string Unprotect(string tenantId, Guid externalRequestId, string protectedCapability)
        => For(tenantId, externalRequestId).Unprotect(protectedCapability);
    private IDataProtector For(string tenantId, Guid externalRequestId)
        => provider.CreateProtector(Purpose, tenantId, externalRequestId.ToString("N"));
}
