using Contentverse.Modules.Repository;
using Contentverse.Modules.Viewer;
using Contentverse.Thumbnailing;

namespace Contentverse.Api;

// Owns only request streams. Permanent objects are created by the single repository commit.
internal sealed class PendingFileUploadBatch : IDisposable
{
    internal List<DocumentArtifactUpload> Artifacts { get; } = [];
    private readonly List<IDisposable> owned = [];

    internal static async Task<PendingFileUploadBatch> ExpandAsync(IFormCollection form,
        IDocumentCapabilityService capabilities, string tenantId, Guid roomId, CancellationToken ct)
    {
        var batch = new PendingFileUploadBatch();
        try
        {
            var files = form.Files.GetFiles("files");
            var ids = form["pendingContentItemId"];
            if (ids.Count != 0 && (ids.Count != files.Count || ids.Any(id => !Guid.TryParse(id, out var parsed) || parsed == Guid.Empty) || ids.Distinct().Count() != ids.Count))
                throw new ArgumentException("Pending file identities are invalid.");
            for (var index = 0; index < files.Count; index++)
            {
                var file = files[index];
                var source = form.Files.GetFile($"originalSource_{index}");
                Guid? itemId = ids.Count == 0 ? null : Guid.Parse(ids[index]!);
                var input = source ?? file;
                var sourceStream = input.OpenReadStream(); batch.owned.Add(sourceStream);
                if (source is not null)
                {
                    if (source.Length == 0 || source.Length > PdfCopyConverter.MaximumBytes || !PdfCopyFormats.Supports(source.FileName) ||
                        !Path.GetExtension(file.FileName).Equals(".pdf", StringComparison.OrdinalIgnoreCase) ||
                        !file.ContentType.Equals("application/pdf", StringComparison.OrdinalIgnoreCase) || file.Length > PdfCopyConverter.MaximumBytes)
                        throw new ArgumentException("Invalid pending PDF source.");
                    var policy = await capabilities.ResolveAsync(new(tenantId, roomId, source.FileName, source.ContentType, source.Length, true), ct);
                    var pdfPolicy = await capabilities.ResolveAsync(new(tenantId, roomId, file.FileName, file.ContentType, file.Length, true), ct);
                    if (!policy.Actions.Store.Allowed || !policy.Actions.Edit.Allowed || !policy.Actions.CreateVersion.Allowed ||
                        !pdfPolicy.Actions.Annotate.Allowed || !pdfPolicy.Actions.CreateVersion.Allowed)
                        throw new ArgumentException("PDF-copy editing is disabled by the effective file policy.");
                    using var validation = new MemoryStream();
                    await file.CopyToAsync(validation, ct); validation.Position = 0;
                    using var pdf = new Syncfusion.Pdf.Parsing.PdfLoadedDocument(validation);
                    if (pdf.Pages.Count == 0 || pdf.Pages.Count > 200) throw new ArgumentException("Invalid PDF page count.");
                }
                var expanded = await EmailUploadBatch.ExpandAsync([new(sourceStream, Path.GetFileName(input.FileName), input.ContentType,
                    source is null ? DocumentArtifactType.Original : DocumentArtifactType.Other)], capabilities, tenantId, roomId, ct);
                batch.owned.Add(expanded);
                var sourceIndex = batch.Artifacts.Count;
                batch.Artifacts.Add(expanded.Artifacts[0] with { Ordinal = sourceIndex, NewContentItemId = source is null ? itemId : null });
                if (source is not null)
                {
                    var pdfStream = file.OpenReadStream(); batch.owned.Add(pdfStream);
                    batch.Artifacts.Add(new(pdfStream, Path.GetFileName(file.FileName), "application/pdf", DocumentArtifactType.Original,
                        Ordinal: batch.Artifacts.Count, PdfSourceOrdinal: sourceIndex, NewContentItemId: itemId));
                }
                foreach (var attachment in expanded.Artifacts.Skip(1))
                    batch.Artifacts.Add(attachment with { Ordinal = batch.Artifacts.Count, EmailSourceOrdinal = sourceIndex });
                if (batch.Artifacts.Count > 500) throw new ArgumentException("An upload may contain at most 500 files including sources and attachments.");
            }
            return batch;
        }
        catch { batch.Dispose(); throw; }
    }
    public void Dispose() { foreach (var resource in owned) resource.Dispose(); }
}
