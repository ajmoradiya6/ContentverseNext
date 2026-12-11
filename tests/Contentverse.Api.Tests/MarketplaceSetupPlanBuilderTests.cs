using Contentverse.Modules.Marketplace;
using Xunit;

namespace Contentverse.Api.Tests;

public sealed class MarketplaceSetupPlanBuilderTests
{
    [Fact]
    public void Preview_orders_dependencies_and_explains_the_customer_action_before_installation()
    {
        var pack = new MarketplacePackDefinition(
            "guided", "1.0.0", "Guided pack", "A guided setup", "Contentverse",
            MarketplacePackCategory.GeneralBusiness, "1.0.0", new string('c', 64),
            [new("documents", "documents", "Documents", "Stored documents", "file", true, [])],
            [], [new("system", "Business system", "Shares approved records", true, ["record.send"])],
            [], [new("form", "Generated form", "Creates a document", true, MarketplaceResourceKind.GenerationTemplate)])
        {
            AssignmentSlots = [new("reviewer", "Review", "Reviews the result", true)]
        };

        var result = MarketplaceSetupPlanBuilder.Preview(pack);
        var steps = result.Steps.ToArray();

        Assert.Equal(MarketplaceSetupStepKind.Review, steps[0].Kind);
        Assert.True(steps.Single(value => value.Kind == MarketplaceSetupStepKind.DocumentTypes).PerformedAutomatically);
        Assert.True(Array.FindIndex(steps, value => value.Kind == MarketplaceSetupStepKind.FormsAndTemplates)
            < Array.FindIndex(steps, value => value.Kind == MarketplaceSetupStepKind.PeopleAndGroups));
        Assert.True(Array.FindIndex(steps, value => value.Kind == MarketplaceSetupStepKind.PeopleAndGroups)
            < Array.FindIndex(steps, value => value.Kind == MarketplaceSetupStepKind.ConnectionsAndAdapters));
        Assert.All(result.Steps, step => Assert.False(string.IsNullOrWhiteSpace(step.CustomerAction)));
    }

    [Fact]
    public void Orders_only_relevant_steps_and_explains_why_each_is_needed()
    {
        var pack = new MarketplacePackDefinition(
            "general-review", "1.0.0", "General review", "Review work", "Contentverse",
            MarketplacePackCategory.GeneralBusiness, "1.0.0", new string('a', 64),
            [], [], [], [], [])
        {
            AssignmentSlots = [new("reviewer", "Review approval", "Approves the work", true)]
        };
        var installation = new MarketplacePackInstallation(Guid.NewGuid(), "tenant",
            pack.PackCode, pack.Version, MarketplaceInstallationStatus.SetupRequired, 1,
            "user", DateTimeOffset.UtcNow, "user", DateTimeOffset.UtcNow,
            new Dictionary<string, Guid>(), new Dictionary<string, string>(), new Dictionary<string, Guid>());

        var result = MarketplaceSetupPlanBuilder.Build(pack, installation, 0, 0, 0);

        Assert.Equal(MarketplaceSetupStepKind.Review, result.Steps[0].Kind);
        Assert.Equal(MarketplaceSetupStepKind.PeopleAndGroups, result.Steps[1].Kind);
        Assert.Equal(MarketplaceSetupStepStatus.Current, result.Steps[1].Status);
        Assert.DoesNotContain(result.Steps, step => step.Kind == MarketplaceSetupStepKind.ConnectionsAndAdapters);
        Assert.All(result.Steps, step => Assert.False(string.IsNullOrWhiteSpace(step.Why)));
    }

    [Fact]
    public void Resume_position_is_the_first_incomplete_required_dependency()
    {
        var pack = new MarketplacePackDefinition(
            "connected-review", "1.0.0", "Connected review", "Review work", "Contentverse",
            MarketplacePackCategory.GeneralBusiness, "1.0.0", new string('b', 64),
            [], [], [new("erp", "ERP", "Sends approved work", true, ["document.create"])], [], []);
        var installation = new MarketplacePackInstallation(Guid.NewGuid(), "tenant",
            pack.PackCode, pack.Version, MarketplaceInstallationStatus.SetupRequired, 1,
            "user", DateTimeOffset.UtcNow, "user", DateTimeOffset.UtcNow,
            new Dictionary<string, Guid>(), new Dictionary<string, string>(), new Dictionary<string, Guid>());

        var result = MarketplaceSetupPlanBuilder.Build(pack, installation, 0, 0, 0);

        Assert.Equal(MarketplaceSetupStepKind.ConnectionsAndAdapters,
            result.Steps.Single(step => step.Status == MarketplaceSetupStepStatus.Current).Kind);
    }

    [Fact]
    public void Legacy_role_value_does_not_satisfy_a_new_stable_assignment_step()
    {
        var pack = new MarketplacePackDefinition(
            "assignment-upgrade", "2.0.0", "Assignment upgrade", "Review work", "Contentverse",
            MarketplacePackCategory.GeneralBusiness, "1.0.0", new string('d', 64), [], [], [], [], [])
        {
            AssignmentSlots = [new("reviewer", "Review the work", "Select a reviewer", true)]
        };
        var installation = new MarketplacePackInstallation(Guid.NewGuid(), "tenant",
            pack.PackCode, pack.Version, MarketplaceInstallationStatus.SetupRequired, 1,
            "user", DateTimeOffset.UtcNow, "user", DateTimeOffset.UtcNow,
            new Dictionary<string, Guid>(), new Dictionary<string, string> { ["reviewer"] = "legacy-reviewer" },
            new Dictionary<string, Guid>());

        var result = MarketplaceSetupPlanBuilder.Build(pack, installation, 0, 0, 0);
        var people = result.Steps.Single(step => step.Kind == MarketplaceSetupStepKind.PeopleAndGroups);

        Assert.Equal(MarketplaceSetupStepStatus.Current, people.Status);
        Assert.Contains(people.Issues, issue => issue.Contains("Choose who performs", StringComparison.Ordinal));
    }
}
