using Contentverse.Modules.Workflows;

namespace Contentverse.Modules.Workflows.Tests;

public sealed class WorkflowAssignmentPolicyTests
{
    [Theory]
    [InlineData("AnyOne", 7, null, null, 1)]
    [InlineData("Everyone", 7, null, null, 7)]
    [InlineData("Minimum", 7, "3", null, 3)]
    [InlineData("Percentage", 3, null, "50", 2)]
    [InlineData("Percentage", 7, null, "60", 5)]
    [InlineData("Sequential", 4, null, null, 4)]
    public void Calculates_safe_completion_thresholds(
        string rule, int participants, string? minimum, string? percentage, int expected)
    {
        Assert.Equal(expected, WorkflowAssignmentPolicy.RequiredCompletions(
            rule, participants, minimum, percentage));
    }

    [Fact]
    public void Describes_group_assignment_in_plain_language()
    {
        Assert.Equal("Anyone in Claims Team can complete this action.",
            WorkflowAssignmentPolicy.Describe("Claims Team", "AnyOne"));
    }
}
