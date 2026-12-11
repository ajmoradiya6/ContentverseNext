using Contentverse.Thumbnailing;
using Contentverse.Modules.Repository;
using Contentverse.Modules.Viewer;

namespace Contentverse.Api;

internal sealed class EmailUploadBatch : IDisposable
{
    internal List<DocumentArtifactUpload> Artifacts { get; } = [];
    private readonly List<Stream> owned = [];
    internal static async Task<EmailUploadBatch> ExpandAsync(IEnumerable<DocumentArtifactUpload> inputs,
        IDocumentCapabilityService capabilities, string tenantId, Guid? roomId, CancellationToken ct)
    {
        var batch = new EmailUploadBatch();
        try
        {
            foreach (var input in inputs)
            {
                var parentIndex = batch.Artifacts.Count;
                batch.Artifacts.Add(input with { Ordinal = parentIndex });
                if (!EmailDocumentReader.Supports(input.FileName)) continue;
                var originalPosition = input.Content.Position;
                EmailDocument email;
                try { email = EmailDocumentReader.Read(input.Content, input.FileName); }
                catch (Exception ex) when (ex is not OperationCanceledException) { throw new ArgumentException("The email could not be parsed safely. No files were added. " + (ex is InvalidDataException ? ex.Message : "The message may use an unsupported format."), ex); }
                finally { input.Content.Position = originalPosition; }
                foreach (var part in email.Attachments)
                {
                    var policy = await capabilities.ResolveAsync(new(tenantId, roomId, part.Name, part.MediaType, part.Data.Length, true), ct);
                    if (!policy.Actions.Store.Allowed) throw new ArgumentException($"Attachment '{part.Name}' cannot be stored under the current file policy. No files were added.");
                    if (batch.Artifacts.Count >= 100) throw new ArgumentException("An upload may contain at most 100 files including email attachments.");
                    var stream = new MemoryStream(part.Data, false); batch.owned.Add(stream);
                    batch.Artifacts.Add(new(stream, part.Name, part.MediaType, DocumentArtifactType.Original,
                        Ordinal: batch.Artifacts.Count, EmailSourceOrdinal: parentIndex, EmailAttachmentIndex: part.Index));
                }
            }
            return batch;
        }
        catch { batch.Dispose(); throw; }
    }
    public void Dispose() { foreach (var stream in owned) stream.Dispose(); }
}
