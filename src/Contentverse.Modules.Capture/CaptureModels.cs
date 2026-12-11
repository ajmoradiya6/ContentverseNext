using System.Security.Cryptography;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Contentverse.Contracts.Jobs;
using Contentverse.Modules.Repository;

namespace Contentverse.Modules.Capture;

public enum CaptureSourceKind
{
    DesktopAgent,
    NetworkScanner,
    WatchedFolder,
    Email,
    Api,
    Mobile
}

public enum CaptureFolderGroupingMode
{
    FirstLevelFolder,
    LeafFolder,
    File
}

public enum CaptureMetadataPopulationMode
{
    Automatic,
    Assisted,
    Manual,
    External
}

public enum CaptureContentSearchMode
{
    Disabled,
    ViewerOnly,
    Repository
}

public enum CaptureAiProcessingMode
{
    Manual,
    OnDemand,
    Automatic
}

public enum CaptureAiPageSelectionMode
{
    FirstPage,
    RelevantPages,
    SelectedPages,
    EntireDocument
}

public sealed record CaptureAiProcessingPolicy(
    CaptureAiProcessingMode Mode,
    CaptureAiPageSelectionMode PageSelectionMode,
    bool ClassifyDocuments,
    bool ExtractMetadata,
    bool CreateSemanticIndex,
    int MaximumPagesPerRequest)
{
    public bool UsesAi => Mode != CaptureAiProcessingMode.Manual &&
        (ClassifyDocuments || ExtractMetadata || CreateSemanticIndex);
}

public sealed record CaptureAiWorkloadDecision(
    bool Allowed,
    string ReasonCode,
    int RequestedPageCount,
    int MaximumPagesPerRequest,
    bool RequiresBackgroundJob);

public enum CaptureSessionStatus
{
    Open,
    Queued,
    Processing,
    NeedsReview,
    Completed,
    Failed,
    Expired,
    Duplicate
}

public sealed record CaptureProcessingProgress(
    Guid SessionId,
    string TenantId,
    string Stage,
    string? CurrentItem,
    int CompletedItems,
    int TotalItems,
    DateTimeOffset UpdatedAt);

public sealed record ActiveCaptureSession(CaptureSession Session, CaptureProcessingProgress Progress);

public sealed record CaptureInboxItem(
    CaptureSession Session,
    string ProfileName,
    string SourceName,
    IReadOnlyList<CaptureInboxPage> Pages,
    bool IsHeld,
    DateTimeOffset RetainUntil);

public sealed record CaptureInboxPage(
    Guid PageId, int Ordinal, string FileName, string MediaType, long SizeBytes, DateTimeOffset CapturedAt);

public sealed record CaptureInboxSession(CaptureSession Session, DateTimeOffset RetainUntil);

public sealed record CaptureProfile(
    Guid ProfileId,
    string TenantId,
    string Name,
    CaptureSourceKind SourceKind,
    Guid RoomId,
    Guid? FolderId,
    Guid DocumentTypeId,
    Guid? WorkflowId,
    string DocumentNamePattern,
    string? DestinationPathPattern,
    IReadOnlyDictionary<string, string?> DefaultMetadata,
    IReadOnlyDictionary<string, string> ScannerSettings,
    decimal AutomaticProcessingThreshold,
    bool IsEnabled,
    long RowVersion,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record SaveCaptureProfileCommand(
    Guid? ProfileId,
    string TenantId,
    string Name,
    CaptureSourceKind SourceKind,
    Guid RoomId,
    Guid? FolderId,
    Guid DocumentTypeId,
    Guid? WorkflowId,
    string DocumentNamePattern,
    string? DestinationPathPattern,
    IReadOnlyDictionary<string, string?>? DefaultMetadata,
    IReadOnlyDictionary<string, string>? ScannerSettings,
    decimal AutomaticProcessingThreshold,
    bool IsEnabled,
    long? ExpectedRowVersion,
    string ChangedBy);

public sealed record CaptureSession(
    Guid SessionId,
    string TenantId,
    Guid ProfileId,
    CaptureSourceKind SourceKind,
    Guid RoomId,
    Guid? FolderId,
    Guid DocumentTypeId,
    long DocumentTypeRowVersion,
    Guid? WorkflowId,
    int? WorkflowVersionNumber,
    string DocumentNamePattern,
    string? DestinationPathPattern,
    IReadOnlyDictionary<string, string?> DefaultMetadata,
    IReadOnlyDictionary<string, string> ScannerSettings,
    decimal AutomaticProcessingThreshold,
    string InitiatedBy,
    CaptureSessionStatus Status,
    int? ExpectedPageCount,
    int PageCount,
    long TotalBytes,
    Guid? DocumentId,
    string? FailureCode,
    string? FailureMessage,
    decimal? AutomationConfidence,
    string? AutomationResultJson,
    bool ReviewApproved,
    DateTimeOffset ExpiresAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? CompletedAt);

public sealed record CreateCaptureSessionCommand(
    Guid SessionId,
    string TenantId,
    CaptureProfile Profile,
    long DocumentTypeRowVersion,
    int? WorkflowVersionNumber,
    string InitiatedBy,
    string AgentTokenHash,
    int? ExpectedPageCount,
    DateTimeOffset ExpiresAt);

public sealed record CaptureSourceIdentity(
    string Fingerprint,
    string Name,
    string RelativePath,
    Guid? WatchId);

public sealed record CaptureSourceSessionResult(
    CaptureSession Session,
    bool AlreadyExisted,
    bool UploadRequired);

public sealed record CaptureSourceFinalizationResult(
    CaptureSession Session,
    bool DuplicateSuppressed,
    Guid? ExistingSessionId);

public static class CaptureSourceFingerprint
{
    public static string FromCommittedPages(
        CaptureSession session, IReadOnlyList<PlannedCapturePage> pages)
    {
        if (!CaptureSessionSettings.UsesSingleDocumentGrouping(session) ||
            !session.ScannerSettings.TryGetValue(CaptureSessionSettings.SourceRelativePath, out var relativePath) ||
            string.IsNullOrWhiteSpace(relativePath))
            throw new CaptureStateException("Capture source identity requires a folder-import relative path.");
        var manifest = new StringBuilder("v1\nsource:")
            .Append(Normalize(relativePath)).Append('\n');
        foreach (var planned in pages)
            manifest.Append("page:").Append(planned.Page.Ordinal).Append(':')
                .Append(Normalize(planned.Page.FileName)).Append(':')
                .Append(planned.Page.PlaintextSizeBytes).Append(':')
                .Append(planned.Page.PlaintextSha256).Append(':')
                .Append(planned.RotationDegrees).Append(':')
                .Append(planned.DocumentGroup?.ToString(CultureInfo.InvariantCulture) ?? "-").Append('\n');
        foreach (var metadata in session.DefaultMetadata.OrderBy(item => item.Key, StringComparer.OrdinalIgnoreCase))
            manifest.Append("metadata:").Append(metadata.Key.Trim().ToUpperInvariant()).Append(':')
                .Append(metadata.Value ?? "null").Append('\n');
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(manifest.ToString())));
    }

    private static string Normalize(string value) => value.Replace('\\', '/').Trim().ToUpperInvariant();
}

public sealed record CapturePage(
    Guid PageId,
    Guid SessionId,
    string TenantId,
    int Ordinal,
    string FileName,
    string MediaType,
    string StorageId,
    string ObjectKey,
    string EncryptionKeyId,
    long PlaintextSizeBytes,
    long CiphertextSizeBytes,
    string PlaintextSha256,
    DateTimeOffset CapturedAt);

public sealed record ExpiredCaptureSession(
    Guid SessionId,
    string TenantId,
    string InitiatedBy,
    int PageCount,
    long TotalBytes);

public sealed record CaptureStagingCleanupClaim(
    Guid ClaimId,
    Guid SessionId,
    string TenantId,
    string InitiatedBy,
    CaptureSessionStatus SessionStatus,
    int Attempt,
    IReadOnlyList<CapturePage> Pages,
    IReadOnlyList<CaptureUploadChunk>? UploadChunks = null,
    IReadOnlyList<CaptureProcessingArtifact>? ProcessingArtifacts = null);

public sealed record CaptureProcessingCandidateResult(
    int CandidateOrdinal,
    bool Applied,
    decimal Confidence,
    bool RequiresReview,
    string ReasonCode,
    string ResultJson,
    IReadOnlyList<CaptureOcrPageResult> PageResults);

public sealed record CaptureProcessingArtifact(
    Guid ArtifactId,
    string TenantId,
    Guid SessionId,
    int CandidateOrdinal,
    string ArtifactType,
    int Ordinal,
    string FileName,
    string MediaType,
    string StorageId,
    string ObjectKey,
    string EncryptionKeyId,
    long PlaintextSizeBytes,
    long CiphertextSizeBytes,
    string PlaintextSha256,
    DateTimeOffset CreatedAt);

public sealed record CaptureProcessingCheckpoint(
    string TenantId,
    Guid SessionId,
    decimal InitialConfidence,
    string InitialResultJson,
    IReadOnlyList<CaptureProcessingCandidateResult> CandidateResults,
    IReadOnlyList<CaptureProcessingArtifact> Artifacts,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record SaveCaptureProcessingCheckpointCommand(
    string TenantId,
    Guid SessionId,
    decimal InitialConfidence,
    string InitialResultJson,
    IReadOnlyList<CaptureProcessingCandidateResult> CandidateResults,
    IReadOnlyList<CaptureProcessingArtifact> Artifacts,
    DocumentProcessingWriteClaim ProcessingClaim);

public sealed record CaptureStagingCleanupSweep(
    IReadOnlyList<ExpiredCaptureSession> ExpiredSessions,
    IReadOnlyList<CaptureStagingCleanupClaim> Claims);

public sealed record CommitCapturePageCommand(
    Guid PageId,
    Guid SessionId,
    string TenantId,
    int Ordinal,
    string FileName,
    string MediaType,
    string StorageId,
    string ObjectKey,
    string EncryptionKeyId,
    long PlaintextSizeBytes,
    long CiphertextSizeBytes,
    string PlaintextSha256,
    DateTimeOffset CapturedAt);

public sealed record CapturePageCommitResult(CapturePage Page, bool AlreadyExisted);

public sealed record CaptureWatchEnrollment(
    Guid WatchId,
    string TenantId,
    Guid ProfileId,
    string CreatedBy,
    bool IsEnabled,
    DateTimeOffset? LastHeartbeatAt,
    string? LastError,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public static class CaptureSessionSettings
{
    public const string GroupingMode = "contentverse.groupingMode";
    public const string SourceFolderName = "contentverse.sourceFolderName";
    public const string SourceBatchId = "contentverse.sourceBatchId";
    public const string ExternalDocumentId = "contentverse.externalDocumentId";
    public const string SourceRelativePath = "contentverse.sourceRelativePath";
    public const string SingleDocumentGrouping = "SingleDocument";
    public const string InteractiveReview = "contentverse.interactiveReview";
    public const string AutoDeskew = "contentverse.autoDeskew";
    public const string AutoCrop = "contentverse.autoCrop";
    public const string AutoContrast = "contentverse.autoContrast";
    public const string Despeckle = "contentverse.despeckle";
    public const string RemoveBlankPages = "contentverse.removeBlankPages";
    public const string BlankPageInkThresholdPercent = "contentverse.blankPageInkThresholdPercent";
    public const string BlankPageSeparators = "contentverse.blankPageSeparators";
    public const string BarcodeSeparators = "contentverse.barcodeSeparators";
    public const string FixedPagesPerDocument = "contentverse.fixedPagesPerDocument";
    public const string RequireCompleteFixedBatch = "contentverse.requireCompleteFixedBatch";
    public const string MixedDocumentTypes = "contentverse.mixedDocumentTypes";
    public const string DocumentClassificationThreshold = "contentverse.documentClassificationThreshold";
    public const string DocumentTypeSnapshots = "contentverse.documentTypeSnapshots";
    public const string FolderGroupingMode = "contentverse.folderGroupingMode";
    public const string FolderMetadataMappings = "contentverse.folderMetadataMappings";
    public const string WatchInputPath = "contentverse.watchInputPath";
    public const string WatchProcessedFolder = "contentverse.watchProcessedFolder";
    public const string WatchErrorFolder = "contentverse.watchErrorFolder";
    public const string WatchStabilitySeconds = "contentverse.watchStabilitySeconds";
    public const string WatchPollSeconds = "contentverse.watchPollSeconds";
    public const string WatchRetryCount = "contentverse.watchRetryCount";
    public const string AcquisitionComplete = "contentverse.acquisitionComplete";
    public const string PagePlan = "contentverse.pagePlan";
    public const string InboxHeld = "contentverse.inboxHeld";
    public const string MetadataPopulationMode = "contentverse.metadataPopulationMode";
    public const string ContentSearchMode = "contentverse.contentSearchMode";
    public const string AiProcessingMode = "contentverse.ai.processingMode";
    public const string AiPageSelectionMode = "contentverse.ai.pageSelectionMode";
    public const string AiClassifyDocuments = "contentverse.ai.classifyDocuments";
    public const string AiExtractMetadata = "contentverse.ai.extractMetadata";
    public const string AiCreateSemanticIndex = "contentverse.ai.createSemanticIndex";
    public const string AiMaximumPagesPerRequest = "contentverse.ai.maximumPagesPerRequest";

    public static bool UsesSingleDocumentGrouping(CaptureSession session) =>
        session.ScannerSettings.TryGetValue(GroupingMode, out var value) &&
        string.Equals(value, SingleDocumentGrouping, StringComparison.OrdinalIgnoreCase);

    public static bool UsesInteractiveReview(IReadOnlyDictionary<string, string> settings) =>
        settings.TryGetValue(InteractiveReview, out var value) && bool.TryParse(value, out var enabled) && enabled;

    public static bool UsesMixedDocumentTypes(IReadOnlyDictionary<string, string> settings) =>
        UsesAutomaticAiClassification(settings) ||
        settings.TryGetValue(MixedDocumentTypes, out var value) && bool.TryParse(value, out var enabled) && enabled;

    public static bool UsesAutomaticAiClassification(IReadOnlyDictionary<string, string>? settings) =>
        AiPolicy(settings) is { Mode: CaptureAiProcessingMode.Automatic, ClassifyDocuments: true };

    public static bool UsesAutomaticAiExtraction(IReadOnlyDictionary<string, string>? settings) =>
        AiPolicy(settings) is { Mode: CaptureAiProcessingMode.Automatic, ExtractMetadata: true };

    public static CaptureMetadataPopulationMode MetadataMode(IReadOnlyDictionary<string, string>? settings) =>
        EnumSetting(settings, MetadataPopulationMode, CaptureMetadataPopulationMode.Automatic);

    public static CaptureContentSearchMode ContentSearch(IReadOnlyDictionary<string, string>? settings) =>
        EnumSetting(settings, ContentSearchMode, CaptureContentSearchMode.ViewerOnly);

    public static bool UsesOcrMetadata(IReadOnlyDictionary<string, string>? settings) =>
        !UsesAutomaticAiExtraction(settings) &&
        MetadataMode(settings) is CaptureMetadataPopulationMode.Automatic or CaptureMetadataPopulationMode.Assisted;

    public static bool RequiresTextRecognition(IReadOnlyDictionary<string, string>? settings) =>
        UsesOcrMetadata(settings) || ContentSearch(settings) != CaptureContentSearchMode.Disabled ||
        settings is not null && UsesMixedDocumentTypes(settings) && !UsesAutomaticAiClassification(settings);

    public static bool RequiresMetadataConfirmation(IReadOnlyDictionary<string, string>? settings) =>
        MetadataMode(settings) == CaptureMetadataPopulationMode.Assisted ||
        MetadataMode(settings) == CaptureMetadataPopulationMode.Manual && !UsesAutomaticAiExtraction(settings);

    public static CaptureAiProcessingPolicy AiPolicy(IReadOnlyDictionary<string, string>? settings)
    {
        var mode = EnumSetting(settings, AiProcessingMode, CaptureAiProcessingMode.Manual);
        var pageSelection = EnumSetting(settings, AiPageSelectionMode, CaptureAiPageSelectionMode.RelevantPages);
        var maximumPages = IntegerSetting(settings, AiMaximumPagesPerRequest, 20, 1, 100);
        return new CaptureAiProcessingPolicy(
            mode,
            pageSelection,
            BooleanSetting(settings, AiClassifyDocuments, false),
            BooleanSetting(settings, AiExtractMetadata, false),
            BooleanSetting(settings, AiCreateSemanticIndex, false),
            maximumPages);
    }

    public static CaptureAiWorkloadDecision EvaluateAiWorkload(
        IReadOnlyDictionary<string, string>? settings,
        int totalPageCount,
        IReadOnlyCollection<int>? selectedPageOrdinals = null,
        bool automaticProcessingAllowed = false)
    {
        if (totalPageCount < 0) throw new ArgumentOutOfRangeException(nameof(totalPageCount));
        var policy = AiPolicy(settings);
        if (!policy.UsesAi)
            return new(false, "AiManualMode", 0, policy.MaximumPagesPerRequest, false);
        if (policy.Mode == CaptureAiProcessingMode.Automatic && !automaticProcessingAllowed)
            return new(false, "AiAutomaticProcessingNotAllowed", 0, policy.MaximumPagesPerRequest, false);

        var requestedPages = policy.PageSelectionMode switch
        {
            CaptureAiPageSelectionMode.FirstPage => Math.Min(totalPageCount, 1),
            CaptureAiPageSelectionMode.SelectedPages => ValidateSelectedPages(totalPageCount, selectedPageOrdinals),
            CaptureAiPageSelectionMode.RelevantPages => Math.Min(totalPageCount, policy.MaximumPagesPerRequest),
            CaptureAiPageSelectionMode.EntireDocument => totalPageCount,
            _ => throw new ArgumentOutOfRangeException()
        };
        if (requestedPages == 0)
            return new(false, "AiPageSelectionRequired", 0, policy.MaximumPagesPerRequest, false);
        if (requestedPages > policy.MaximumPagesPerRequest)
            return new(false, "AiPageLimitExceeded", requestedPages, policy.MaximumPagesPerRequest, true);
        return new(true, "AiWorkloadAllowed", requestedPages, policy.MaximumPagesPerRequest, false);
    }

    private static T EnumSetting<T>(IReadOnlyDictionary<string, string>? settings, string key, T fallback)
        where T : struct, Enum
    {
        if (settings is null || !settings.TryGetValue(key, out var value) || string.IsNullOrWhiteSpace(value))
            return fallback;
        return Enum.TryParse<T>(value, true, out var parsed)
            ? parsed
            : throw new ArgumentException($"Capture setting '{key}' has an invalid value.");
    }

    private static bool BooleanSetting(
        IReadOnlyDictionary<string, string>? settings, string key, bool fallback)
    {
        if (settings is null || !settings.TryGetValue(key, out var value) || string.IsNullOrWhiteSpace(value))
            return fallback;
        return bool.TryParse(value, out var parsed)
            ? parsed
            : throw new ArgumentException($"Capture setting '{key}' must be true or false.");
    }

    private static int IntegerSetting(
        IReadOnlyDictionary<string, string>? settings, string key, int fallback, int minimum, int maximum)
    {
        if (settings is null || !settings.TryGetValue(key, out var value) || string.IsNullOrWhiteSpace(value))
            return fallback;
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ||
            parsed < minimum || parsed > maximum)
            throw new ArgumentException($"Capture setting '{key}' must be between {minimum} and {maximum}.");
        return parsed;
    }

    private static int ValidateSelectedPages(int totalPageCount, IReadOnlyCollection<int>? selectedPageOrdinals)
    {
        if (selectedPageOrdinals is null || selectedPageOrdinals.Count == 0) return 0;
        if (selectedPageOrdinals.Any(page => page < 1 || page > totalPageCount))
            throw new ArgumentException("AI page selection contains a page outside the document.");
        return selectedPageOrdinals.Distinct().Count();
    }

    public static bool UsesBlankPageSeparators(IReadOnlyDictionary<string, string>? settings)
    {
        if (settings is null || !settings.TryGetValue(BlankPageSeparators, out var value)) return false;
        return bool.TryParse(value, out var enabled)
            ? enabled
            : throw new ArgumentException("Blank-page separator setting must be true or false.");
    }

    public static int? FixedDocumentPageCount(IReadOnlyDictionary<string, string>? settings)
    {
        if (settings is null || !settings.TryGetValue(FixedPagesPerDocument, out var value) ||
            string.IsNullOrWhiteSpace(value) || value == "0") return null;
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) ||
            count is < 1 or > 1000)
            throw new ArgumentException("Fixed pages per document must be between 1 and 1,000.");
        return count;
    }

    public static bool RequiresCompleteFixedBatch(IReadOnlyDictionary<string, string>? settings)
    {
        if (settings is null || !settings.TryGetValue(RequireCompleteFixedBatch, out var value)) return true;
        return bool.TryParse(value, out var required)
            ? required
            : throw new ArgumentException("Complete fixed-batch requirement must be true or false.");
    }
}

public sealed record CaptureWatchedFolderSettings(
    string InputPath,
    string ProcessedFolder,
    string ErrorFolder,
    int StabilitySeconds,
    int PollSeconds,
    int RetryCount)
{
    public static CaptureWatchedFolderSettings From(IReadOnlyDictionary<string, string>? settings)
    {
        settings ??= new Dictionary<string, string>();
        var input = Value(settings, CaptureSessionSettings.WatchInputPath, string.Empty).Trim();
        var processed = Value(settings, CaptureSessionSettings.WatchProcessedFolder, "_processed").Trim();
        var error = Value(settings, CaptureSessionSettings.WatchErrorFolder, "_error").Trim();
        var stability = Integer(settings, CaptureSessionSettings.WatchStabilitySeconds, 30, 5, 3600);
        var poll = Integer(settings, CaptureSessionSettings.WatchPollSeconds, 5, 1, 300);
        var retry = Integer(settings, CaptureSessionSettings.WatchRetryCount, 3, 0, 10);
        if (processed.Length is 0 or > 128 || error.Length is 0 or > 128 ||
            processed is "." or ".." || error is "." or ".." ||
            processed.IndexOfAny(['/', '\\', '\0']) >= 0 || error.IndexOfAny(['/', '\\', '\0']) >= 0 ||
            processed.Equals(error, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Watched-folder processed and error folder names are invalid.");
        return new(input, processed, error, stability, poll, retry);
    }

    private static string Value(IReadOnlyDictionary<string, string> settings, string key, string fallback) =>
        settings.TryGetValue(key, out var value) ? value : fallback;

    private static int Integer(IReadOnlyDictionary<string, string> settings, string key, int fallback, int minimum, int maximum)
    {
        if (!settings.TryGetValue(key, out var value)) return fallback;
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result) ||
            result < minimum || result > maximum)
            throw new ArgumentException($"Watched-folder setting '{key}' must be between {minimum} and {maximum}.");
        return result;
    }
}

public static class CaptureFolderImportSettings
{
    public static CaptureFolderGroupingMode GroupingMode(IReadOnlyDictionary<string, string>? settings)
    {
        if (settings is null || !settings.TryGetValue(CaptureSessionSettings.FolderGroupingMode, out var value) ||
            string.IsNullOrWhiteSpace(value)) return CaptureFolderGroupingMode.FirstLevelFolder;
        return Enum.TryParse<CaptureFolderGroupingMode>(value, true, out var mode)
            ? mode
            : throw new ArgumentException("Folder grouping mode is invalid.");
    }

    public static IReadOnlyDictionary<string, int> MetadataMappings(IReadOnlyDictionary<string, string>? settings)
    {
        if (settings is null || !settings.TryGetValue(CaptureSessionSettings.FolderMetadataMappings, out var json) ||
            string.IsNullOrWhiteSpace(json)) return new Dictionary<string, int>();
        Dictionary<string, int>? mappings;
        try { mappings = JsonSerializer.Deserialize<Dictionary<string, int>>(json); }
        catch (JsonException exception) { throw new ArgumentException("Folder metadata mappings are invalid.", exception); }
        mappings ??= new Dictionary<string, int>();
        if (mappings.Count > 50 || mappings.Any(item => string.IsNullOrWhiteSpace(item.Key) ||
            item.Key.Length > 128 || item.Value is < 1 or > 32))
            throw new ArgumentException("Folder metadata mappings must use field keys and segment positions from 1 to 32.");
        return new Dictionary<string, int>(mappings, StringComparer.OrdinalIgnoreCase);
    }

    public static IReadOnlyDictionary<string, string?> ResolveMetadata(
        IReadOnlyDictionary<string, string>? settings,
        string sourceRelativePath,
        IEnumerable<string> allowedFieldKeys)
    {
        var mappings = MetadataMappings(settings);
        if (mappings.Count == 0) return new Dictionary<string, string?>();
        var allowed = allowedFieldKeys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var segments = sourceRelativePath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(item => item.Trim()).Where(item => item.Length > 0).ToArray();
        var result = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var mapping in mappings)
        {
            if (!allowed.Contains(mapping.Key))
                throw new ArgumentException($"Folder metadata mapping field '{mapping.Key}' is not part of the selected Document Type.");
            if (mapping.Value > segments.Length)
                throw new ArgumentException($"Folder path does not contain segment {mapping.Value} required for '{mapping.Key}'.");
            result[mapping.Key] = JsonSerializer.Serialize(segments[mapping.Value - 1]);
        }
        return result;
    }
}

public sealed record CaptureDocumentTypeSnapshot(
    Guid DocumentTypeId,
    long RowVersion,
    string TypeCode,
    string Name,
    Guid? WorkflowId,
    int? WorkflowVersionNumber);

public static class CaptureDocumentTypeClassificationSettings
{
    public const decimal DefaultThreshold = 0.80m;

    public static decimal Threshold(IReadOnlyDictionary<string, string>? settings)
    {
        if (settings is null || !settings.TryGetValue(CaptureSessionSettings.DocumentClassificationThreshold, out var value))
            return DefaultThreshold;
        if (!decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var threshold) ||
            threshold is < 0.50m or > 1m)
            throw new ArgumentException("Document classification threshold must be between 0.50 and 1.00.");
        return threshold;
    }

    public static IReadOnlyList<CaptureDocumentTypeSnapshot> Snapshots(IReadOnlyDictionary<string, string> settings)
    {
        if (!settings.TryGetValue(CaptureSessionSettings.DocumentTypeSnapshots, out var json) ||
            string.IsNullOrWhiteSpace(json)) return [];
        var snapshots = JsonSerializer.Deserialize<CaptureDocumentTypeSnapshot[]>(json)
            ?? throw new CaptureStateException("Document Type classification snapshot is invalid.");
        if (snapshots.Length == 0 || snapshots.Any(item => item.DocumentTypeId == Guid.Empty ||
                item.RowVersion <= 0 || string.IsNullOrWhiteSpace(item.TypeCode) || string.IsNullOrWhiteSpace(item.Name)) ||
            snapshots.Select(item => item.DocumentTypeId).Distinct().Count() != snapshots.Length)
            throw new CaptureStateException("Document Type classification snapshot is invalid.");
        return snapshots;
    }
}

public sealed record CaptureImageProcessingSettings(
    bool AutoDeskew,
    bool AutoCrop,
    bool AutoContrast,
    bool Despeckle,
    bool RemoveBlankPages,
    decimal BlankPageInkThresholdPercent,
    bool BarcodeSeparators)
{
    public const decimal DefaultBlankPageInkThresholdPercent = 0.5m;

    public static CaptureImageProcessingSettings From(IReadOnlyDictionary<string, string>? settings)
    {
        settings ??= new Dictionary<string, string>();
        var inkThreshold = DecimalValue(settings, CaptureSessionSettings.BlankPageInkThresholdPercent,
            DefaultBlankPageInkThresholdPercent);
        if (inkThreshold is < 0.05m or > 5m)
            throw new ArgumentException("Blank-page ink threshold must be between 0.05 and 5.00 percent.");
        return new(
            BooleanValue(settings, CaptureSessionSettings.AutoDeskew, true),
            BooleanValue(settings, CaptureSessionSettings.AutoCrop, false),
            BooleanValue(settings, CaptureSessionSettings.AutoContrast, false),
            BooleanValue(settings, CaptureSessionSettings.Despeckle, false),
            BooleanValue(settings, CaptureSessionSettings.RemoveBlankPages, true),
            inkThreshold,
            BooleanValue(settings, CaptureSessionSettings.BarcodeSeparators, true));
    }

    private static bool BooleanValue(IReadOnlyDictionary<string, string> settings, string key, bool fallback)
    {
        if (!settings.TryGetValue(key, out var value)) return fallback;
        if (!bool.TryParse(value, out var result))
            throw new ArgumentException($"Capture setting '{key}' must be true or false.");
        return result;
    }

    private static decimal DecimalValue(
        IReadOnlyDictionary<string, string> settings, string key, decimal fallback)
    {
        if (!settings.TryGetValue(key, out var value)) return fallback;
        if (!decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var result))
            throw new ArgumentException($"Capture setting '{key}' must be a number.");
        return result;
    }
}

public sealed record CapturePagePlanItem(Guid PageId, int RotationDegrees, int? DocumentGroup = null);
public sealed record PlannedCapturePage(CapturePage Page, int RotationDegrees, int? DocumentGroup);

public static class CapturePagePlanning
{
    public static IReadOnlyList<PlannedCapturePage> Apply(
        CaptureSession session, IReadOnlyList<CapturePage> pages)
    {
        if (!session.ScannerSettings.TryGetValue(CaptureSessionSettings.PagePlan, out var json) ||
            string.IsNullOrWhiteSpace(json))
            return pages.OrderBy(page => page.Ordinal)
                .Select(page => new PlannedCapturePage(page, 0, null)).ToArray();
        var plan = JsonSerializer.Deserialize<CapturePagePlanItem[]>(json)
            ?? throw new CaptureStateException("Capture page plan is invalid.");
        if (plan.Length == 0 || plan.Select(item => item.PageId).Distinct().Count() != plan.Length)
            throw new CaptureStateException("Capture page plan must contain unique pages.");
        var byId = pages.ToDictionary(page => page.PageId);
        var result = new List<PlannedCapturePage>(plan.Length);
        var usesManualGroups = plan.Any(item => item.DocumentGroup is not null);
        if (usesManualGroups && plan.Any(item => item.DocumentGroup is null))
            throw new CaptureStateException("Manual document boundaries must assign every selected page.");
        var expectedGroup = 1;
        for (var index = 0; index < plan.Length; index++)
        {
            var item = plan[index];
            if (!byId.TryGetValue(item.PageId, out var page))
                throw new CaptureStateException("Capture page plan references an unavailable page.");
            if (item.RotationDegrees is not (0 or 90 or 180 or 270))
                throw new CaptureStateException("Capture page rotation must be 0, 90, 180, or 270 degrees.");
            if (usesManualGroups)
            {
                if (index > 0 && item.DocumentGroup == expectedGroup + 1) expectedGroup++;
                if (item.DocumentGroup != expectedGroup)
                    throw new CaptureStateException("Manual document groups must be contiguous, ordered, and start at one.");
            }
            result.Add(new PlannedCapturePage(page with { Ordinal = index + 1 },
                item.RotationDegrees, item.DocumentGroup));
        }
        return result;
    }
}

public sealed record CaptureOperationsHealth(
    long Open,
    long Queued,
    long Processing,
    long NeedsReview,
    long Completed,
    long Failed,
    long PagesCaptured,
    long BytesCaptured,
    long Expired,
    long StagingObjectCount,
    long StagingBytes,
    long CleanupFailureCount,
    long ActiveCleanupLeaseCount,
    long StaleProcessingCount,
    long OverdueOpenCount,
    long WatchErrorCount,
    DateTimeOffset? OldestStagingAt,
    bool HealthAlertActive,
    DateTimeOffset? HealthAlertActivatedAt,
    DateTimeOffset? HealthAlertLastNotificationAt,
    DateTimeOffset SampledAt);

public sealed class CaptureConcurrencyException(string message) : InvalidOperationException(message);
public sealed class CaptureNotFoundException(string message) : InvalidOperationException(message);
public sealed class CaptureStateException(string message) : InvalidOperationException(message);
public sealed class CaptureAuthenticationException(string message) : UnauthorizedAccessException(message);
public sealed class CaptureNeedsReviewException(
    string reasonCode,
    string message,
    decimal confidence,
    string resultJson) : InvalidOperationException(message)
{
    public string ReasonCode { get; } = reasonCode;
    public decimal Confidence { get; } = confidence;
    public string ResultJson { get; } = resultJson;
}

public static class CaptureSecurity
{
    public static string CreateAgentToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    public static string HashAgentToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token)) throw new CaptureAuthenticationException("Capture agent token is required.");
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    }

    public static bool TokenMatches(string token, string expectedHash)
    {
        var actual = Convert.FromHexString(HashAgentToken(token));
        var expected = Convert.FromHexString(expectedHash);
        return actual.Length == expected.Length && CryptographicOperations.FixedTimeEquals(actual, expected);
    }
}

public static class CaptureFileNameHeader
{
    public const string EncodedHeaderName = "X-Contentverse-File-Name-Encoded";

    public static string Encode(string fileName) => Convert.ToBase64String(Encoding.UTF8.GetBytes(fileName))
        .TrimEnd('=')
        .Replace('+', '-')
        .Replace('/', '_');

    public static bool TryDecode(string value, out string fileName)
    {
        fileName = string.Empty;
        if (string.IsNullOrWhiteSpace(value)) return false;
        try
        {
            var normalized = value.Replace('-', '+').Replace('_', '/');
            normalized = normalized.PadRight(normalized.Length + ((4 - normalized.Length % 4) % 4), '=');
            fileName = new UTF8Encoding(false, true).GetString(Convert.FromBase64String(normalized));
            return !string.IsNullOrWhiteSpace(fileName);
        }
        catch (FormatException) { return false; }
        catch (DecoderFallbackException) { return false; }
    }
}

public static class CaptureObjectKey
{
    public static string Create(string tenantId, Guid sessionId, Guid objectId)
    {
        if (string.IsNullOrWhiteSpace(tenantId)) throw new ArgumentException("Tenant ID is required.");
        var tenantSegment = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(tenantId))).ToLowerInvariant()[..24];
        return $"tenants/{tenantSegment}/capture/sessions/{sessionId:N}/pages/{objectId:N}.cvobj";
    }

    public static string CreateUploadChunk(string tenantId, Guid sessionId, Guid uploadId, Guid objectId)
    {
        if (string.IsNullOrWhiteSpace(tenantId)) throw new ArgumentException("Tenant ID is required.");
        var tenantSegment = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(tenantId))).ToLowerInvariant()[..24];
        return $"tenants/{tenantSegment}/capture/sessions/{sessionId:N}/uploads/{uploadId:N}/{objectId:N}.cvobj";
    }

    public static string CreateProcessingArtifact(string tenantId, Guid sessionId, Guid objectId)
    {
        if (string.IsNullOrWhiteSpace(tenantId)) throw new ArgumentException("Tenant ID is required.");
        var tenantSegment = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(tenantId))).ToLowerInvariant()[..24];
        return $"tenants/{tenantSegment}/capture/sessions/{sessionId:N}/processing/{objectId:N}.cvobj";
    }
}

public static class CaptureProfileValidator
{
    public static void Validate(SaveCaptureProfileCommand command)
    {
        if (string.IsNullOrWhiteSpace(command.TenantId)) throw new ArgumentException("Tenant ID is required.");
        if (string.IsNullOrWhiteSpace(command.Name) || command.Name.Trim().Length > 120)
            throw new ArgumentException("Capture profile name is required and must not exceed 120 characters.");
        if (command.RoomId == Guid.Empty) throw new ArgumentException("A destination room is required.");
        if (command.DocumentTypeId == Guid.Empty) throw new ArgumentException("A Document Type is required.");
        if (string.IsNullOrWhiteSpace(command.DocumentNamePattern) || command.DocumentNamePattern.Length > 255)
            throw new ArgumentException("Document name pattern is required and must not exceed 255 characters.");
        CaptureDestinationPath.ValidatePattern(command.DestinationPathPattern);
        if (command.AutomaticProcessingThreshold is < 0.5m or > 1m)
            throw new ArgumentException("Automatic processing threshold must be between 0.50 and 1.00.");
        if (command.DefaultMetadata?.Count > 100) throw new ArgumentException("Capture profile metadata cannot exceed 100 fields.");
        if (command.ScannerSettings?.Count > 50) throw new ArgumentException("Scanner settings cannot exceed 50 values.");
        _ = CaptureImageProcessingSettings.From(command.ScannerSettings);
        var fixedPages = CaptureSessionSettings.FixedDocumentPageCount(command.ScannerSettings);
        var blankPageSeparators = CaptureSessionSettings.UsesBlankPageSeparators(command.ScannerSettings);
        _ = CaptureSessionSettings.RequiresCompleteFixedBatch(command.ScannerSettings);
        var barcodeSeparators = CaptureImageProcessingSettings.From(command.ScannerSettings).BarcodeSeparators;
        if (fixedPages is not null && barcodeSeparators)
            throw new ArgumentException("Fixed-page batching and barcode separators cannot be enabled together.");
        if (blankPageSeparators && fixedPages is not null)
            throw new ArgumentException("Blank-page separators and fixed-page batching cannot be enabled together.");
        if (blankPageSeparators && barcodeSeparators)
            throw new ArgumentException("Blank-page and barcode separators cannot be enabled together.");
        _ = CaptureDocumentTypeClassificationSettings.Threshold(command.ScannerSettings);
        _ = CaptureSessionSettings.MetadataMode(command.ScannerSettings);
        _ = CaptureSessionSettings.ContentSearch(command.ScannerSettings);
        _ = CaptureSessionSettings.AiPolicy(command.ScannerSettings);
        _ = CaptureFolderImportSettings.GroupingMode(command.ScannerSettings);
        _ = CaptureFolderImportSettings.MetadataMappings(command.ScannerSettings);
        var watch = CaptureWatchedFolderSettings.From(command.ScannerSettings);
        if (command.SourceKind == CaptureSourceKind.WatchedFolder && string.IsNullOrWhiteSpace(watch.InputPath))
            throw new ArgumentException("A watched-folder input path is required.");
        if (command.ScannerSettings?.TryGetValue(CaptureSessionSettings.MixedDocumentTypes, out var mixedValue) == true &&
            !bool.TryParse(mixedValue, out _))
            throw new ArgumentException("Mixed Document Type classification setting must be true or false.");
    }
}

public static class CaptureDestinationPath
{
    public static void ValidatePattern(string? pattern, IReadOnlyCollection<string>? allowedFieldKeys = null)
        => RepositoryFilingPath.ValidatePattern(pattern, allowedFieldKeys);

    public static IReadOnlyList<string> Resolve(string? pattern, IReadOnlyDictionary<string, string?> metadata)
        => RepositoryFilingPath.Resolve(pattern, metadata);
}

public static class CaptureDocumentNaming
{
    public static string Resolve(string pattern, CaptureSession session) =>
        Resolve(pattern, session, session.PageCount, 1);

    public static string Resolve(string pattern, CaptureSession session, int pageCount, int candidateOrdinal)
    {
        var value = pattern
            .Replace("{date}", session.CreatedAt.ToString("yyyy-MM-dd"), StringComparison.OrdinalIgnoreCase)
            .Replace("{sessionId}", session.SessionId.ToString("N"), StringComparison.OrdinalIgnoreCase)
            .Replace("{pageCount}", pageCount.ToString(), StringComparison.OrdinalIgnoreCase)
            .Replace("{candidate}", candidateOrdinal.ToString("D3"), StringComparison.OrdinalIgnoreCase)
            .Replace("{sourceFolderName}", SourceFolderName(session), StringComparison.OrdinalIgnoreCase)
            .Trim();
        return string.IsNullOrWhiteSpace(value) ? $"Scanned document {session.CreatedAt:yyyy-MM-dd HHmmss}" : value;
    }

    private static string SourceFolderName(CaptureSession session) =>
        session.ScannerSettings.TryGetValue(CaptureSessionSettings.SourceFolderName, out var value) &&
        !string.IsNullOrWhiteSpace(value)
            ? value.Trim()
            : "Imported folder";
}

public static class CaptureDocumentMarker
{
    public static string Create(Guid sessionId, int candidateOrdinal = 1) =>
        $"Created automatically from capture session {sessionId:N}, candidate {candidateOrdinal}.";
}
