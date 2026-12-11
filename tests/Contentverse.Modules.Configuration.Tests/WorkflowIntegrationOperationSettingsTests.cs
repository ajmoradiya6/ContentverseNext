using System.Text.Json;
using Contentverse.Modules.Configuration;

namespace Contentverse.Modules.Configuration.Tests;

public sealed class WorkflowIntegrationOperationSettingsTests
{
    [Fact]
    public void Response_document_targets_include_direct_mappings_and_reductions()
    {
        using var settings = JsonDocument.Parse("""
            {
              "workflowOperations": {
                "insurance.policy.find": {
                  "allowSensitiveFieldMappings": true,
                  "responseFieldMappings": {
                    "/policyNumber": "insurance_policy_number"
                  },
                  "responseFieldReductions": [
                    {
                      "arrayPath": "/policies",
                      "operator": "Count",
                      "targetFieldKey": "insurance_policy_match_count"
                    },
                    {
                      "arrayPath": "/decisions",
                      "valuePath": "/limit/currency",
                      "operator": "SingleDistinct",
                      "emptyValue": null,
                      "targetFieldKey": "insurance_coverage_limit_currency"
                    }
                  ]
                }
              }
            }
            """);

        var targets = WorkflowIntegrationOperationSettings.ResponseDocumentFieldTargets(
            settings.RootElement, "insurance.policy.find");

        Assert.Equal(3, targets.Count);
        Assert.Contains("insurance_policy_number", targets);
        Assert.Contains("insurance_policy_match_count", targets);
        Assert.Contains("insurance_coverage_limit_currency", targets);
        Assert.True(WorkflowIntegrationOperationSettings.AllowsSensitiveDocumentFieldMappings(
            settings.RootElement, "insurance.policy.find"));

        var bindings = WorkflowIntegrationOperationSettings.ResponseDocumentFieldBindings(
            settings.RootElement, "insurance.policy.find");
        Assert.Contains(bindings, value =>
            value.TargetFieldKey == "insurance_policy_number"
            && value.BindingKind == WorkflowIntegrationResponseBindingKind.Direct
            && value.SourcePath == "/policyNumber");
        Assert.Contains(bindings, value =>
            value.TargetFieldKey == "insurance_policy_match_count"
            && value.BindingKind == WorkflowIntegrationResponseBindingKind.Reduction
            && value.SourcePath == "/policies"
            && value.ReductionOperator == "Count"
            && value.EmptyValueJson is null);
        Assert.Contains(bindings, value =>
            value.TargetFieldKey == "insurance_coverage_limit_currency"
            && value.BindingKind == WorkflowIntegrationResponseBindingKind.Reduction
            && value.SourcePath == "/decisions"
            && value.ValuePath == "/limit/currency"
            && value.ReductionOperator == "SingleDistinct"
            && value.EmptyValueJson == "null");
    }

    [Fact]
    public void Response_document_targets_fail_closed_for_unknown_or_malformed_operations()
    {
        using var settings = JsonDocument.Parse("""
            {
              "workflowOperations": {
                "known": {
                  "responseFieldMappings": {
                    "/value": "invalid target"
                  }
                }
              }
            }
            """);

        Assert.Empty(WorkflowIntegrationOperationSettings.ResponseDocumentFieldTargets(
            settings.RootElement, "unknown"));
        Assert.Empty(WorkflowIntegrationOperationSettings.ResponseDocumentFieldTargets(
            settings.RootElement, "known"));
        Assert.False(WorkflowIntegrationOperationSettings.AllowsSensitiveDocumentFieldMappings(
            settings.RootElement, "known"));
    }
}
