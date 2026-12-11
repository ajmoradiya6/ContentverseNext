using Contentverse.Modules.Workflows;

namespace Contentverse.Modules.Workflows.Tests;

public sealed class WorkflowDecisionEvaluatorTests
{
    private static readonly Guid Source = Guid.NewGuid();

    [Fact]
    public void Select_UsesNumericMetadataComparison()
    {
        var high = Edge("amount >= 1000");
        var fallback = Edge("default");

        var selected = WorkflowDecisionEvaluator.Select(
            [high, fallback],
            new Dictionary<string, string?> { ["amount"] = "1250.50" });

        Assert.Equal(high.EdgeId, selected?.EdgeId);
    }

    [Fact]
    public void Select_UsesDefaultWhenNoConditionMatches()
    {
        var finance = Edge("department == 'Finance'");
        var fallback = Edge("else");

        var selected = WorkflowDecisionEvaluator.Select(
            [finance, fallback],
            new Dictionary<string, string?> { ["department"] = "Legal" });

        Assert.Equal(fallback.EdgeId, selected?.EdgeId);
    }

    [Fact]
    public void Evaluate_SupportsBooleanFieldShorthand()
    {
        Assert.True(WorkflowDecisionEvaluator.Evaluate(
            "urgent",
            new Dictionary<string, string?> { ["urgent"] = "true" }));
    }

    [Fact]
    public void Evaluate_SupportsNestedStructuredAndOrRules()
    {
        const string condition = """
            {"version":1,"logic":"And","rules":[{"field":"metadata.amount","operator":"GreaterThanOrEqual","value":"1000"}],"groups":[{"logic":"Or","rules":[{"field":"document.roomName","operator":"Equals","value":"Finance"},{"field":"metadata.urgent","operator":"IsTrue","value":""}],"groups":[]}]}
            """;

        Assert.True(WorkflowDecisionEvaluator.Evaluate(condition,
            new Dictionary<string, string?>
            {
                ["amount"] = "1250",
                ["document.roomName"] = "Legal",
                ["urgent"] = "true"
            }));
        Assert.Contains("AND", WorkflowDecisionEvaluator.Describe(condition));
    }

    [Fact]
    public void Structured_default_is_used_only_as_fallback()
    {
        var selected = WorkflowDecisionEvaluator.Select(
            [Edge("{\"version\":1,\"logic\":\"And\",\"rules\":[{\"field\":\"metadata.amount\",\"operator\":\"GreaterThan\",\"value\":\"1000\"}],\"groups\":[]}"), Edge("{\"version\":1,\"default\":true}")],
            new Dictionary<string, string?> { ["amount"] = "20" });

        Assert.NotNull(selected);
        Assert.True(WorkflowDecisionEvaluator.IsDefault(selected.Condition));
        Assert.Equal("Otherwise", WorkflowDecisionEvaluator.Describe(selected.Condition));
    }

    [Fact]
    public void Evaluate_supports_bounded_field_to_field_comparisons()
    {
        const string condition = """
            {"version":1,"logic":"And","rules":[{"field":"metadata.insurance_currency","operator":"Equals","valueField":"metadata.insurance_financial_currency"}],"groups":[]}
            """;

        var context = new Dictionary<string, string?>
        {
            ["insurance_currency"] = "USD",
            ["insurance_financial_currency"] = "USD"
        };

        Assert.True(WorkflowDecisionEvaluator.IsValidStructuredCondition(condition));
        Assert.True(WorkflowDecisionEvaluator.Evaluate(condition, context));
        Assert.Contains("field metadata.insurance_financial_currency",
            WorkflowDecisionEvaluator.Describe(condition));
    }

    [Fact]
    public void Evaluate_rejects_a_field_to_field_currency_mismatch()
    {
        const string condition = """
            {"version":1,"logic":"And","rules":[{"field":"metadata.insurance_currency","operator":"Equals","valueField":"metadata.insurance_financial_currency"}],"groups":[]}
            """;

        Assert.False(WorkflowDecisionEvaluator.Evaluate(condition,
            new Dictionary<string, string?>
            {
                ["insurance_currency"] = "USD",
                ["insurance_financial_currency"] = "EUR"
            }));

        Assert.False(WorkflowDecisionEvaluator.Evaluate(condition,
            new Dictionary<string, string?> { ["insurance_currency"] = "USD" }));
    }

    private static WorkflowEdgeDefinition Edge(string condition)
        => new(Guid.NewGuid(), Source, Guid.NewGuid(), null, condition);
}
