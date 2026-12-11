using System.Text;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Repository;
using Xunit;

namespace Contentverse.Api.Tests;

public sealed class RepositoryPermissionAuditReportFormatterTests
{
    private static readonly RepositoryPermissionAuditRecord Sample = new(
        Guid.Parse("11111111-1111-1111-1111-111111111111"),
        "22222222-2222-2222-2222-222222222222", "Akshay Admin",
        AuditAction.RepositoryAccessChanged, "RepositoryFolder",
        "33333333-3333-3333-3333-333333333333", true, null,
        new Dictionary<string, string>
        {
            ["resourceName"] = "Employee records",
            ["assignmentCount"] = "2",
            ["assignments"] = "HR Group: Contributor, Legal: No access"
        },
        new DateTimeOffset(2026, 8, 16, 14, 30, 0, TimeSpan.Zero));

    [Fact]
    public void Csv_contains_readable_columns_and_escaped_values()
    {
        var csv = Encoding.UTF8.GetString(RepositoryPermissionAuditReportFormatter.CreateCsv([Sample]));
        Assert.Contains("Administrator,Action,Target,Details,Result", csv);
        Assert.Contains("\"Akshay Admin\",\"Access changed\",\"Employee records\"", csv);
        Assert.Contains("\"Succeeded\"", csv);
    }

    [Fact]
    public void Pdf_is_a_complete_landscape_report()
    {
        var pdf = RepositoryPermissionAuditReportFormatter.CreatePdf(
            [Sample], "Contoso", "Records: 1; Action: All", Sample.OccurredAt);
        var text = Encoding.ASCII.GetString(pdf);
        Assert.StartsWith("%PDF-1.4", text);
        Assert.Contains("/MediaBox [0 0 792 612]", text);
        Assert.Contains("ContentverseNext - Permission history", text);
        Assert.EndsWith("%%EOF\n", text);

        var samplePath = Environment.GetEnvironmentVariable("CONTENTVERSE_PERMISSION_PDF_SAMPLE");
        if (!string.IsNullOrWhiteSpace(samplePath)) File.WriteAllBytes(samplePath, pdf);
    }

    [Fact]
    public void Certification_pdf_contains_campaign_compliance_evidence()
    {
        var campaign = new RepositoryAccessCertificationCampaign(Guid.NewGuid(), "tenant", "Quarterly HR review",
            Guid.NewGuid(), null, "Human Resources", Sample.OccurredAt, Sample.OccurredAt.AddDays(14),
            "Active", 1, 1, 0, 0, 0, null, 1, ReviewerUserIds: []);
        var item = new RepositoryAccessCertificationItem(Guid.NewGuid(), campaign.CampaignId,
            "PermanentAssignment", Guid.NewGuid(), "Group", Guid.NewGuid(), "HR Group", "Contributor",
            "Human Resources", null, "Pending", null, null, null);
        var pdf = Encoding.ASCII.GetString(RepositoryPermissionAuditReportFormatter.CreateCertificationPdf(
            campaign, [item], "Contoso", Sample.OccurredAt));
        Assert.StartsWith("%PDF-1.4", pdf);
        Assert.Contains("Access certification report", pdf);
        Assert.Contains("Quarterly HR review", pdf);
        Assert.Contains("HR Group", pdf);
        Assert.EndsWith("%%EOF\n", pdf);
    }
}
