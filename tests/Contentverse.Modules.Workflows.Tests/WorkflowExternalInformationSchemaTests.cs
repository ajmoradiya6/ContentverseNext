using Contentverse.Modules.Workflows;

namespace Contentverse.Modules.Workflows.Tests;

public sealed class WorkflowExternalInformationSchemaTests
{
    [Fact]
    public void ParsesBoundedTypedSchemaWithoutExposingInvalidEntries()
    {
        const string json = """
            {"fields":[
              {"key":"claim_number","label":"Claim number","type":"Text","required":true,"maximumLength":80,"targetFieldKey":"claim_number"},
              {"key":"bad entry","label":"Invalid","type":"Text","targetFieldKey":"invalid"}
            ]}
            """;

        Assert.False(WorkflowExternalInformationSchema.TryParse(json, out var fields, out var errors));
        Assert.Single(fields);
        Assert.Equal("claim_number", fields[0].Key);
        Assert.NotEmpty(errors);
    }

    [Fact]
    public void RejectsMultiplePublicFieldsMappedToOneInternalTarget()
    {
        const string json = """
            {"fields":[
              {"key":"first","label":"First","type":"Text","targetFieldKey":"claim_number"},
              {"key":"second","label":"Second","type":"Text","targetFieldKey":"claim_number"}
            ]}
            """;

        Assert.False(WorkflowExternalInformationSchema.TryParse(json, out _, out var errors));
        Assert.Contains(errors, error => error.Contains("unique target", StringComparison.Ordinal));
    }

    [Fact]
    public void ValidatesAndNormalizesTypedSubmission()
    {
        WorkflowExternalInformationFieldDefinition[] fields =
        [
            new("amount", "Amount", "Number", true, 40, "claim_amount"),
            new("received", "Received", "Date", true, 10, "received_date"),
            new("confirmed", "Confirmed", "Boolean", false, 5, "confirmed")
        ];

        var values = WorkflowExternalInformationSchema.ValidateSubmission(fields,
            new Dictionary<string, string?>
            {
                ["amount"] = "1234.50",
                ["received"] = "2026-08-20",
                ["confirmed"] = "true"
            });

        Assert.Equal(1234.50m, values["amount"]);
        Assert.Equal("2026-08-20", values["received"]);
        Assert.Equal(true, values["confirmed"]);
    }

    [Fact]
    public void RejectsUnknownOrMissingRequiredSubmissionValues()
    {
        WorkflowExternalInformationFieldDefinition[] fields =
        [new("policy_number", "Policy number", "Text", true, 100, "policy_number")];

        Assert.Throws<UnifiedDocumentWorkflowValidationException>(() =>
            WorkflowExternalInformationSchema.ValidateSubmission(fields,
                new Dictionary<string, string?> { ["unexpected"] = "value" }));
        Assert.Throws<UnifiedDocumentWorkflowValidationException>(() =>
            WorkflowExternalInformationSchema.ValidateSubmission(fields, null));
    }
}
