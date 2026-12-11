using Contentverse.Modules.DocumentTypes;
using Contentverse.Modules.Repository;

namespace Contentverse.Api;

internal static class WorkflowAttachmentPolicy
{
    internal static bool AllowsSupportingFiles(bool? allowMultipleFiles, string contentType)
        => allowMultipleFiles ?? string.Equals(contentType,
            "application/vnd.contentverse.compound-document+json", StringComparison.OrdinalIgnoreCase);

    internal static async ValueTask<bool> ResolveAsync(
        string tenantId, DocumentRecord document, IDocumentTypeRepository documentTypes,
        CancellationToken cancellationToken)
    {
        if (document.DocumentTypeId is Guid typeId)
        {
            var definition = await documentTypes.FindAsync(tenantId, typeId, cancellationToken);
            return definition is not null && AllowsSupportingFiles(definition.AllowMultipleFiles, document.ContentType);
        }
        return AllowsSupportingFiles(null, document.ContentType);
    }
}
