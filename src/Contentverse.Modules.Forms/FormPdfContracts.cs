using System.Text.Json;
using System.Text.Json.Nodes;

namespace Contentverse.Modules.Forms;

public sealed record FormPdfInspection(
    int PageCount,
    IReadOnlyList<FormPdfSourceField> SourceFields);

public sealed record FormPdfBrand(
    string OrganizationName,
    string PrimaryColor,
    string PrimaryForeground,
    string? SupportText,
    string? SupportUrl,
    byte[]? LogoBytes,
    string? LogoMediaType);

public sealed record FormPdfRenderContext(
    string SubmissionReference,
    DateTimeOffset SubmittedAt,
    string FormVersion,
    string DefinitionHash,
    IReadOnlyList<string> SupportingFileNames,
    FormPdfBrand? Brand = null,
    IReadOnlyDictionary<string, IReadOnlyList<string>>? SupportingFilesByField = null,
    string? FormDescription = null);

public interface IFormPdfProcessor
{
    FormPdfInspection Inspect(Stream pdf);
    ValueTask RenderCompletedAsync(Stream template, JsonElement definition, JsonElement responses,
        FormPdfRenderContext context, Stream destination, CancellationToken cancellationToken = default);
    ValueTask RenderCompletedWebFormAsync(JsonElement definition, JsonElement responses,
        FormPdfRenderContext context, Stream destination, CancellationToken cancellationToken = default);
}

public static class FormPdfObjectKey
{
    public static string Create(string tenantId, Guid formId, Guid formVersionId, Guid objectId)
    {
        var tenantSegment = string.Concat(tenantId.ToLowerInvariant()
            .Select(character => char.IsLetterOrDigit(character) || character is '-' or '_' ? character : '-')).Trim('-');
        if (string.IsNullOrWhiteSpace(tenantSegment))
            throw new ArgumentException("Tenant ID cannot produce an empty storage key.", nameof(tenantId));
        return $"tenants/{tenantSegment}/forms/{formId:N}/versions/{formVersionId:N}/templates/{objectId:N}.cvobj";
    }
}

public static class FormPdfDefinition
{
    public static JsonElement AttachTemplate(JsonElement definition, string fileName, string sha256,
        int pageCount, int sourceFieldCount)
    {
        var root = JsonNode.Parse(definition.GetRawText())?.AsObject()
            ?? throw new FormValidationException("DefinitionObjectRequired", "The form definition must be an object.");
        var existing = root["pdfLayout"] as JsonObject;
        var placements = existing?["placements"]?.DeepClone() ?? new JsonArray();
        var needsReview = placements is JsonArray list && list.Count > 0;
        root["pdfLayout"] = new JsonObject
        {
            ["status"] = needsReview ? "NeedsReview" : "Ready",
            ["template"] = new JsonObject
            {
                ["fileName"] = fileName,
                ["sha256"] = sha256,
                ["pageCount"] = pageCount,
                ["sourceFieldCount"] = sourceFieldCount
            },
            ["placements"] = placements
        };
        using var updated = JsonDocument.Parse(root.ToJsonString());
        return updated.RootElement.Clone();
    }
}
