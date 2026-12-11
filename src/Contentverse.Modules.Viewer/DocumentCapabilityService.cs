namespace Contentverse.Modules.Viewer;

public sealed class DocumentCapabilityService(
    IDocumentFormatCatalog catalog,
    IDocumentFormatPolicyRepository policies) : IDocumentCapabilityService
{
    public async ValueTask<DocumentCapabilityDecision> ResolveAsync(
        DocumentCapabilityRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.TenantId))
            throw new ArgumentException("Tenant is required.", nameof(request));

        var definition = catalog.Resolve(request.FileName, request.MediaType);
        var policy = await policies.ResolveAsync(
            request.TenantId,
            request.RoomId,
            definition.FormatCode,
            cancellationToken);

        var sizeExceeded = policy?.MaxSizeBytes is long maximum && request.SizeBytes > maximum;
        var scope = policy is null ? "Platform" : policy.RoomId is null ? "Tenant" : "Room";

        return new DocumentCapabilityDecision(
            definition.FormatCode,
            definition.DisplayName,
            definition.Handler,
            DocumentFormatCatalog.NormalizeExtension(request.FileName),
            DocumentFormatCatalog.NormalizeMediaType(request.MediaType),
            definition.RequiresServerPreparation,
            scope,
            policy?.MaxSizeBytes,
            new DocumentResolvedActions(
                Resolve("store", definition.Actions.Store, policy, request.CanManageDocuments, sizeExceeded, true),
                Resolve("preview", definition.Actions.Preview, policy, true, false, false),
                Resolve("edit", definition.Actions.Edit && (OfficeEditingFormats.Supports(request.FileName) || PdfCopyFormats.Supports(request.FileName)), policy, request.CanManageDocuments, sizeExceeded, true),
                Resolve("annotate", definition.Actions.Annotate, policy, request.CanManageDocuments, false, true),
                Resolve("redact", definition.Actions.Redact, policy, request.CanManageDocuments, false, true),
                Resolve("split", definition.Actions.Split, policy, request.CanManageDocuments, false, true),
                Resolve("merge", definition.Actions.Merge, policy, request.CanManageDocuments, false, true),
                Resolve("print", definition.Actions.Print, policy, true, false, false),
                Resolve("export", definition.Actions.Export, policy, true, false, false),
                Resolve("compare", definition.Actions.Compare, policy, true, false, false),
                Resolve("sign", definition.Actions.Sign, policy, request.CanManageDocuments, false, true),
                Resolve("index", definition.Actions.Index, policy, true, false, false),
                Resolve("thumbnail", definition.Actions.Thumbnail, policy, true, false, false),
                Resolve("download", definition.Actions.Download, policy, true, false, false),
                Resolve("createVersion", definition.Actions.CreateVersion, policy, request.CanManageDocuments, sizeExceeded, true)));
    }

    private static DocumentCapabilityAction Resolve(
        string action,
        bool platformAllowed,
        DocumentFormatPolicy? policy,
        bool permissionAllowed,
        bool sizeExceeded,
        bool uploadAction)
    {
        if (!platformAllowed) return new(false, "FormatNotSupported");
        if (!permissionAllowed) return new(false, "DocumentPermissionRequired");
        if (uploadAction && policy?.UploadEnabled is false) return new(false, PolicyReason(policy));
        if (sizeExceeded) return new(false, "FileTooLarge");
        if (policy is not null &&
            policy.ActionOverrides.TryGetValue(action, out var enabled) &&
            !enabled)
            return new(false, PolicyReason(policy));
        return new(true, null);
    }

    private static string PolicyReason(DocumentFormatPolicy policy) =>
        policy.RoomId is null ? "DisabledByTenantPolicy" : "DisabledByRoomPolicy";
}
