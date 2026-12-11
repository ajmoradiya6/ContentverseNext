using System.Globalization;
using System.Text;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Repository;

namespace Contentverse.Api;

internal static class RepositoryPermissionAuditReportFormatter
{
    public static byte[] CreateCertificationCsv(RepositoryAccessCertificationCampaign campaign,
        IReadOnlyList<RepositoryAccessCertificationItem> items, DateTimeOffset generatedAt)
    {
        var output = new StringBuilder();
        output.AppendLine(string.Join(',', new[] { "Campaign", "Resource", "Status", "Starts", "Due", "Generated" }.Select(Csv)));
        output.AppendLine(string.Join(',', new[] { campaign.Name, campaign.ResourceName, campaign.Status,
            campaign.StartsAt.ToString("O"), campaign.DueAt.ToString("O"), generatedAt.ToString("O") }.Select(Csv)));
        output.AppendLine();
        output.AppendLine(string.Join(',', new[] { "Subject", "Subject type", "Access type", "Role", "Source", "Expires", "Decision", "Decided by", "Decided at", "Note" }.Select(Csv)));
        foreach (var item in items)
            output.AppendLine(string.Join(',', new[] { item.SubjectName, item.SubjectType, item.ItemType, item.RoleName,
                item.SourceResourceName, item.AccessExpiresAt?.ToString("O") ?? "", item.Decision,
                item.DecidedByName ?? "", item.DecidedAt?.ToString("O") ?? "", item.DecisionNote ?? "" }.Select(Csv)));
        return new UTF8Encoding(true).GetBytes(output.ToString());
    }

    public static byte[] CreateCertificationPdf(RepositoryAccessCertificationCampaign campaign,
        IReadOnlyList<RepositoryAccessCertificationItem> items, string tenantName, DateTimeOffset generatedAt)
    {
        const int rowsPerPage = 22;
        var pages = items.Chunk(rowsPerPage).Select(chunk => chunk.ToArray()).ToList();
        if (pages.Count == 0) pages.Add([]);
        var objects = new List<string> { string.Empty, string.Empty, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>" };
        var pageIds = new List<int>();
        for (var index = 0; index < pages.Count; index++)
        {
            var pageId = objects.Count + 1;
            var contentId = pageId + 1;
            pageIds.Add(pageId);
            var content = BuildCertificationPage(campaign, pages[index], tenantName, generatedAt, index + 1, pages.Count);
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 792 612] /Resources << /Font << /F1 3 0 R >> >> /Contents {contentId} 0 R >>");
            objects.Add($"<< /Length {Encoding.ASCII.GetByteCount(content)} >>\nstream\n{content}\nendstream");
        }
        objects[0] = "<< /Type /Catalog /Pages 2 0 R >>";
        objects[1] = $"<< /Type /Pages /Kids [{string.Join(' ', pageIds.Select(id => $"{id} 0 R"))}] /Count {pageIds.Count} >>";
        using var stream = new MemoryStream();
        Write(stream, "%PDF-1.4\n");
        var offsets = new List<long> { 0 };
        for (var index = 0; index < objects.Count; index++) { offsets.Add(stream.Position); Write(stream, $"{index + 1} 0 obj\n{objects[index]}\nendobj\n"); }
        var xref = stream.Position;
        Write(stream, $"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets.Skip(1)) Write(stream, $"{offset:0000000000} 00000 n \n");
        Write(stream, $"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return stream.ToArray();
    }
    public static byte[] CreateCsv(IReadOnlyList<RepositoryPermissionAuditRecord> records)
    {
        var output = new StringBuilder("Date (UTC),Administrator,Action,Target,Details,Result\r\n");
        foreach (var record in records)
        {
            var values = new[] { record.OccurredAt.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                record.ActorDisplayName, DisplayAction(record.Action), DisplayTarget(record),
                DisplayDetails(record.Metadata), record.Succeeded ? "Succeeded" : record.FailureReason ?? "Failed" };
            output.AppendJoin(',', values.Select(Csv)).Append("\r\n");
        }
        return new UTF8Encoding(true).GetBytes(output.ToString());
    }

    public static byte[] CreatePdf(IReadOnlyList<RepositoryPermissionAuditRecord> records, string tenantName,
        string filterSummary, DateTimeOffset generatedAt)
    {
        const int rowsPerPage = 26;
        var pages = records.Chunk(rowsPerPage).Select(chunk => chunk.ToArray()).ToList();
        if (pages.Count == 0) pages.Add([]);
        var objects = new List<string> { string.Empty, string.Empty, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>" };
        var pageIds = new List<int>();
        for (var pageIndex = 0; pageIndex < pages.Count; pageIndex++)
        {
            var pageId = objects.Count + 1;
            var contentId = pageId + 1;
            pageIds.Add(pageId);
            var content = BuildPage(pages[pageIndex], tenantName, filterSummary, generatedAt, pageIndex + 1, pages.Count);
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 792 612] /Resources << /Font << /F1 3 0 R >> >> /Contents {contentId} 0 R >>");
            objects.Add($"<< /Length {Encoding.ASCII.GetByteCount(content)} >>\nstream\n{content}\nendstream");
        }
        objects[0] = "<< /Type /Catalog /Pages 2 0 R >>";
        objects[1] = $"<< /Type /Pages /Kids [{string.Join(' ', pageIds.Select(id => $"{id} 0 R"))}] /Count {pageIds.Count} >>";
        using var stream = new MemoryStream();
        Write(stream, "%PDF-1.4\n");
        var offsets = new List<long> { 0 };
        for (var index = 0; index < objects.Count; index++)
        {
            offsets.Add(stream.Position);
            Write(stream, $"{index + 1} 0 obj\n{objects[index]}\nendobj\n");
        }
        var xref = stream.Position;
        Write(stream, $"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets.Skip(1)) Write(stream, $"{offset:0000000000} 00000 n \n");
        Write(stream, $"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return stream.ToArray();
    }

    public static string DisplayAction(string action) => action switch
    {
        AuditAction.RepositoryAccessCertificationCreated => "Certification created",
        AuditAction.RepositoryAccessCertificationItemDecided => "Access certified",
        AuditAction.RepositoryAccessCertificationReportExported => "Certification exported",
        AuditAction.RepositoryAccessCertificationTemplateSaved => "Certification schedule saved",
        AuditAction.RepositoryAccessCertificationBulkAttested => "Access bulk attested",
        AuditAction.RepositoryAccessCertificationCancelled => "Certification cancelled",
        AuditAction.RepositoryAccessCertificationReviewersSaved => "Certification reviewers saved",
        AuditAction.RepositoryAccessRiskScanned => "Access risks scanned",
        AuditAction.RepositoryAccessRiskTriaged => "Access risk triaged",
        AuditAction.RepositoryAccessRiskRemediated => "Access risk remediated",
        AuditAction.RepositoryPermissionSimulated => "Permission simulated",
        AuditAction.RepositoryRoleSaved => "Role saved",
        AuditAction.RepositoryGroupSaved => "Group saved",
        AuditAction.RepositoryAccessChanged => "Access changed",
        AuditAction.RepositoryAccessInherited => "Inheritance restored",
        AuditAction.RepositoryPermissionReportExported => "Report exported",
        AuditAction.RepositoryAccessRequested => "Access requested",
        AuditAction.RepositoryAccessRequestDecided => "Request decided",
        AuditAction.RepositoryAccessGrantReviewed => "Grant reviewed",
        AuditAction.RepositoryGovernancePolicySaved => "Policy saved",
        AuditAction.RepositoryApprovalDelegationSaved => "Approvers saved",
        AuditAction.RepositoryApprovalDelegationInherited => "Approver inheritance restored",
        _ => action
    };

    public static string DisplayTarget(RepositoryPermissionAuditRecord record) =>
        First(record.Metadata, "displayName", "resourceName", "sourceName", "roleCode", "groupCode")
        ?? $"{record.EntityType} {record.EntityId}".Trim();

    public static string DisplayDetails(IReadOnlyDictionary<string, string> metadata)
    {
        var hidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "displayName", "resourceName", "sourceName" };
        return string.Join("; ", metadata.Where(pair => !hidden.Contains(pair.Key)).OrderBy(pair => pair.Key)
            .Select(pair => $"{Friendly(pair.Key)}: {pair.Value}"));
    }

    private static string BuildPage(IReadOnlyList<RepositoryPermissionAuditRecord> records, string tenantName,
        string filterSummary, DateTimeOffset generatedAt, int pageNumber, int pageCount)
    {
        var pdf = new StringBuilder();
        Text(pdf, 36, 572, 18, "ContentverseNext - Permission history");
        Text(pdf, 36, 554, 9, $"Workspace: {tenantName}   Generated: {generatedAt.UtcDateTime:yyyy-MM-dd HH:mm} UTC");
        Text(pdf, 36, 540, 8, filterSummary);
        pdf.Append("0.86 G 36 529 m 756 529 l S\n");
        Text(pdf, 36, 514, 8, "DATE (UTC)"); Text(pdf, 125, 514, 8, "ADMINISTRATOR");
        Text(pdf, 245, 514, 8, "ACTION"); Text(pdf, 345, 514, 8, "TARGET / DETAILS");
        var y = 492;
        foreach (var record in records)
        {
            Text(pdf, 36, y, 8, record.OccurredAt.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
            Text(pdf, 125, y, 8, Limit(record.ActorDisplayName, 23)); Text(pdf, 245, y, 8, Limit(DisplayAction(record.Action), 19));
            Text(pdf, 345, y, 8, Limit(DisplayTarget(record), 66)); Text(pdf, 345, y - 11, 7, Limit(DisplayDetails(record.Metadata), 94));
            pdf.Append($"0.92 G 36 {y - 17} m 756 {y - 17} l S\n"); y -= 18;
        }
        Text(pdf, 36, 22, 7, "ContentverseNext permission administration audit report");
        Text(pdf, 710, 22, 7, $"{pageNumber} / {pageCount}");
        return pdf.ToString();
    }

    private static string BuildCertificationPage(RepositoryAccessCertificationCampaign campaign,
        IReadOnlyList<RepositoryAccessCertificationItem> items, string tenantName, DateTimeOffset generatedAt,
        int pageNumber, int pageCount)
    {
        var pdf = new StringBuilder();
        Text(pdf, 36, 572, 18, "ContentverseNext - Access certification report");
        Text(pdf, 36, 553, 10, campaign.Name);
        Text(pdf, 36, 537, 8, $"Workspace: {tenantName}   Resource: {campaign.ResourceName}   Status: {campaign.Status}");
        Text(pdf, 36, 524, 8, $"Review: {campaign.StartsAt:yyyy-MM-dd} to {campaign.DueAt:yyyy-MM-dd}   Generated: {generatedAt.UtcDateTime:yyyy-MM-dd HH:mm} UTC");
        Text(pdf, 36, 510, 8, $"Evidence: {campaign.TotalItems} total | {campaign.PendingItems} pending | {campaign.AttestedItems} attested | {campaign.ExtendedItems} extended | {campaign.RevokedItems} revoked");
        pdf.Append("0.86 G 36 499 m 756 499 l S\n");
        Text(pdf, 36, 484, 8, "SUBJECT"); Text(pdf, 180, 484, 8, "ROLE / SOURCE"); Text(pdf, 390, 484, 8, "ACCESS"); Text(pdf, 510, 484, 8, "DECISION / REVIEWER");
        var y = 464;
        foreach (var item in items)
        {
            Text(pdf, 36, y, 8, Limit(item.SubjectName, 27)); Text(pdf, 36, y - 11, 7, item.SubjectType);
            Text(pdf, 180, y, 8, Limit(item.RoleName, 34)); Text(pdf, 180, y - 11, 7, Limit(item.SourceResourceName, 38));
            Text(pdf, 390, y, 8, item.ItemType == "TemporaryGrant" ? "Temporary" : "Permanent");
            Text(pdf, 390, y - 11, 7, item.AccessExpiresAt is null ? "" : $"Expires {item.AccessExpiresAt:yyyy-MM-dd}");
            Text(pdf, 510, y, 8, item.Decision); Text(pdf, 510, y - 11, 7, Limit(item.DecidedByName ?? "Awaiting reviewer", 35));
            pdf.Append($"0.92 G 36 {y - 17} m 756 {y - 17} l S\n"); y -= 19;
        }
        if (campaign.Status == "Cancelled") Text(pdf, 36, 36, 8, $"Cancellation: {campaign.CancellationNote}");
        Text(pdf, 36, 22, 7, "ContentverseNext access certification compliance evidence");
        Text(pdf, 710, 22, 7, $"{pageNumber} / {pageCount}");
        return pdf.ToString();
    }

    private static void Text(StringBuilder output, int x, int y, int size, string value) => output.Append($"BT /F1 {size} Tf {x} {y} Td ({Pdf(Limit(value, 120))}) Tj ET\n");
    private static string Csv(string value) => $"\"{value.Replace("\"", "\"\"")}\"";
    private static string Pdf(string value) => ToAscii(value).Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");
    private static string ToAscii(string value) => new(value.Select(character => character is >= ' ' and <= '~' ? character : ' ').ToArray());
    private static string Limit(string value, int length) => value.Length <= length ? value : value[..Math.Max(0, length - 3)] + "...";
    private static string Friendly(string value) => string.Concat(value.Select((character, index) => index > 0 && char.IsUpper(character) ? $" {char.ToLowerInvariant(character)}" : character.ToString()));
    private static string? First(IReadOnlyDictionary<string, string> metadata, params string[] keys) => keys.Select(key => metadata.TryGetValue(key, out var value) ? value : null).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
    private static void Write(Stream stream, string value) => stream.Write(Encoding.ASCII.GetBytes(value));
}
