using Contentverse.Modules.Workflows;

namespace Contentverse.Modules.Workflows.Tests;

public sealed class WorkflowMetadataExpressionTests
{
    private const string PayableExpression = """
        {
          "operator": "Maximum",
          "operands": [
            { "value": 0 },
            {
              "operator": "Subtract",
              "operands": [
                {
                  "operator": "Minimum",
                  "operands": [
                    { "field": "insurance_submitted_amount" },
                    { "field": "insurance_coverage_limit" }
                  ]
                },
                { "field": "insurance_deductible" }
              ]
            }
          ]
        }
        """;

    [Theory]
    [InlineData("4000", "3000", "0", "3000")]
    [InlineData("4000", "5000", "500", "3500")]
    [InlineData("100", "1000", "250", "0")]
    public void Payable_expression_is_deterministic(
        string submitted,
        string limit,
        string deductible,
        string expected)
    {
        var metadata = new Dictionary<string, string?>
        {
            ["insurance_submitted_amount"] = submitted,
            ["insurance_coverage_limit"] = limit,
            ["insurance_deductible"] = deductible
        };

        Assert.Equal(expected, WorkflowMetadataExpression.Evaluate(PayableExpression, metadata));
    }

    [Fact]
    public void Expression_reports_exact_referenced_fields()
    {
        var fields = WorkflowMetadataExpression.ReferencedFields(PayableExpression);

        Assert.Equal(3, fields.Count);
        Assert.Contains("insurance_submitted_amount", fields);
        Assert.Contains("insurance_coverage_limit", fields);
        Assert.Contains("insurance_deductible", fields);
    }

    [Fact]
    public void Expression_rejects_unknown_operations_and_missing_values()
    {
        Assert.Throws<WorkflowMetadataExpressionException>(() =>
            WorkflowMetadataExpression.ReferencedFields(
                """{"operator":"Execute","operands":[{"value":1}]}"""));
        Assert.Throws<WorkflowMetadataExpressionException>(() =>
            WorkflowMetadataExpression.Evaluate(PayableExpression,
                new Dictionary<string, string?>()));
    }
}
