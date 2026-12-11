using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Contentverse.Contracts.Jobs;
using Contentverse.Contracts.Queues;
using Contentverse.Contracts.Services;
using Contentverse.Modules.Capture;
using Contentverse.Modules.DocumentTypes;
using Contentverse.Modules.Repository;
using Contentverse.Modules.Viewer;
using Contentverse.Modules.Workflows;
using Microsoft.Extensions.Options;

namespace Contentverse.Worker.BatchScanning;

public sealed class BatchScanImportProcessor(
    ICaptureRepository capture,
    IEncryptedObjectStore objectStore,
    IDocumentContentService documents,
    IRepositoryWorkspaceRepository workspace,
    IDocumentTypeRepository documentTypes,
    IWorkflowRepository workflows,
    IWorkflowRuntimeRepository workflowRuntime,
    IDocumentCapabilityService capabilities,
    ICapturePdfRasterizer pdfRasterizer,
    ICaptureAutomationProcessor automation,
    ICaptureFieldExtractionProcessor fieldExtraction,
    ICaptureAutomaticAiProcessor automaticAi,
    IDocumentFullTextRepository fullText,
    IDocumentSemanticIndexRepository semanticIndex,
    IDocumentJobQueue jobs,
    IOptions<CaptureAiOptions> aiOptions,
    ILogger<BatchScanImportProcessor> logger) : IDocumentJobProcessor
{
    public async ValueTask<DocumentProcessingResult> ProcessAsync(
        DocumentProcessingJob job, CancellationToken cancellationToken = default)
    {
        if (job.JobType != DocumentJobType.BatchScanImport)
            return Failed(job, "UnsupportedJobType", "Batch scanning worker received an unsupported job.");
        if (!TrySessionId(job, out var sessionId))
            return Failed(job, "CaptureSessionMissing", "Capture job does not identify a valid session.");
        if (job.LeaseId is not Guid leaseId)
            return Failed(job, "CaptureJobLeaseMissing", "Capture processing requires an owned job lease.");
        var processingClaim = new DocumentProcessingWriteClaim(
            job.JobId, leaseId, job.Attempt, job.JobType.ToString(), "captureSessionId", sessionId.ToString());

        var session = await capture.ClaimSessionAsync(job.TenantId, sessionId, processingClaim, cancellationToken);
        if (session is null)
        {
            var current = await capture.FindSessionAsync(job.TenantId, sessionId, cancellationToken);
            if (current?.Status == CaptureSessionStatus.Completed && current.DocumentId is Guid completedDocumentId)
                return Succeeded(job, completedDocumentId);
            if (current?.Status == CaptureSessionStatus.NeedsReview)
                return ReviewRequired(job, sessionId, current.FailureCode ?? "CaptureNeedsReview",
                    "Capture is waiting for operator review.");
            return Failed(job, "CaptureSessionNotQueued", "Capture session is not available for processing.");
        }

        try
        {
            await ProgressAsync(session, "Preparing", "Validating pages and capture rules", 0,
                Math.Max(session.PageCount, 1), processingClaim, cancellationToken);
            var documentIds = await FinalizeAsync(session, processingClaim, cancellationToken);
            var primaryDocumentId = documentIds[0];
            await capture.CompleteSessionAsync(
                session.TenantId, session.SessionId, primaryDocumentId, processingClaim, cancellationToken);
            await ProgressAsync(session, "Completed", $"Created {documentIds.Count} document(s)",
                documentIds.Count, documentIds.Count, processingClaim, cancellationToken);
            return Succeeded(job, documentIds);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (CaptureNeedsReviewException exception)
        {
            await capture.MarkSessionForReviewAsync(session.TenantId, sessionId, exception.Confidence,
                exception.ReasonCode, exception.ResultJson, processingClaim, cancellationToken);
            await ProgressAsync(
                session, "Needs review", exception.Message, 0, 0, processingClaim, cancellationToken);
            return ReviewRequired(job, sessionId, exception);
        }
        catch (Exception exception)
        {
            logger.LogError("Capture session {CaptureSessionId} failed on attempt {Attempt} with {ErrorType}.",
                sessionId, job.Attempt, exception.GetType().Name);
            if (job.Attempt >= 3)
            {
                await capture.FailSessionAsync(session.TenantId, sessionId, "CaptureFinalizationFailed",
                    "Capture finalization failed.", processingClaim, cancellationToken);
                await ProgressAsync(session, "Failed", "Capture finalization failed.", 0, 0, processingClaim, cancellationToken);
            }
            else
            {
                await capture.ReleaseSessionAsync(session.TenantId, sessionId, processingClaim, cancellationToken);
                await ProgressAsync(session, "Queued", $"Retry {job.Attempt + 1} is waiting", 0, 0,
                    processingClaim, cancellationToken);
            }
            return Failed(job, "CaptureFinalizationFailed", "Capture finalization failed.");
        }
    }

    private async ValueTask<IReadOnlyList<Guid>> FinalizeAsync(
        CaptureSession session, DocumentProcessingWriteClaim processingClaim,
        CancellationToken cancellationToken)
    {
        var capturedPages = await capture.ListPagesAsync(session.TenantId, session.SessionId, cancellationToken);
        var plannedPages = CapturePagePlanning.Apply(session, capturedPages);
        var pages = plannedPages.Select(item => item.Page).ToArray();
        if (pages.Length == 0 ||
            (!session.ScannerSettings.ContainsKey(CaptureSessionSettings.PagePlan) && pages.Length != session.PageCount))
            throw new CaptureStateException("Capture page manifest is incomplete.");
        for (var index = 0; index < pages.Length; index++)
            if (pages[index].Ordinal != index + 1)
                throw new CaptureStateException("Capture page ordinals must be contiguous and start at one.");

        var documentType = await documentTypes.FindAsync(session.TenantId, session.DocumentTypeId, cancellationToken)
            ?? throw new CaptureStateException("Capture Document Type no longer exists.");
        if (documentType.LifecycleStatus != DocumentTypeLifecycleStatus.Active ||
            documentType.RowVersion != session.DocumentTypeRowVersion)
            throw new CaptureStateException("Capture Document Type changed after this session started.");
        var mixedDocumentTypes = CaptureSessionSettings.UsesMixedDocumentTypes(session.ScannerSettings);
        var aiClassification = CaptureSessionSettings.UsesAutomaticAiClassification(session.ScannerSettings);
        var aiExtraction = CaptureSessionSettings.UsesAutomaticAiExtraction(session.ScannerSettings);
        var typeSnapshots = mixedDocumentTypes
            ? CaptureDocumentTypeClassificationSettings.Snapshots(session.ScannerSettings)
            : [new CaptureDocumentTypeSnapshot(documentType.DocumentTypeId, documentType.RowVersion,
                documentType.TypeCode, documentType.Name, session.WorkflowId, session.WorkflowVersionNumber)];
        var eligibleDocumentTypes = new List<DocumentTypeDefinition>(typeSnapshots.Count);
        foreach (var snapshot in typeSnapshots)
        {
            var eligible = await documentTypes.FindAsync(session.TenantId, snapshot.DocumentTypeId, cancellationToken)
                ?? throw new CaptureStateException("An eligible Capture Document Type no longer exists.");
            if (eligible.LifecycleStatus != DocumentTypeLifecycleStatus.Active || eligible.RowVersion != snapshot.RowVersion)
                throw new CaptureStateException($"Capture Document Type '{snapshot.TypeCode}' changed after this session started.");
            eligibleDocumentTypes.Add(eligible);
        }
        var eligibleTypesById = eligibleDocumentTypes.ToDictionary(type => type.DocumentTypeId);
        if (!mixedDocumentTypes && documentType.MaximumDocumentSizeBytes is long maximum &&
            pages.Sum(page => page.PlaintextSizeBytes) > maximum)
            throw new CaptureStateException("Captured pages exceed the Document Type size limit.");

        await ProgressAsync(session, "Validating", "Checking page permissions and limits", 0, pages.Length,
            processingClaim, cancellationToken);
        foreach (var page in pages)
        {
            var decision = await capabilities.ResolveAsync(new DocumentCapabilityRequest(
                session.TenantId, session.RoomId, page.FileName, page.MediaType, page.PlaintextSizeBytes, true),
                cancellationToken);
            if (!decision.Actions.Store.Allowed)
                throw new CaptureStateException($"Captured page {page.Ordinal} is not allowed: {decision.Actions.Store.ReasonCode}.");
        }

        var workflowSelections = new Dictionary<Guid, CommitDocumentWorkflowSelection?>();
        foreach (var snapshot in typeSnapshots)
        {
            CommitDocumentWorkflowSelection? selection = null;
            if (snapshot.WorkflowId is Guid workflowId && snapshot.WorkflowVersionNumber is int workflowVersion)
            {
                var assignment = (await workflows.ListDocumentTypeAssignmentsAsync(
                    session.TenantId, snapshot.DocumentTypeId, cancellationToken))
                    .SingleOrDefault(item => item.WorkflowId == workflowId && item.WorkflowVersionNumber == workflowVersion)
                    ?? throw new CaptureStateException("Capture workflow assignment changed after this session started.");
                selection = new(assignment.WorkflowId, assignment.WorkflowVersionNumber);
            }
            workflowSelections[snapshot.DocumentTypeId] = selection;
        }

        var temporaryRoot = Path.Combine(Path.GetTempPath(), "contentverse-capture", session.SessionId.ToString("N"));
        Directory.CreateDirectory(temporaryRoot);
        try
        {
            var processingCheckpoint = session.ReviewApproved
                ? await capture.FindProcessingCheckpointAsync(session.TenantId, session.SessionId, cancellationToken)
                : null;
            var resumingFromCheckpoint = processingCheckpoint is not null;
            var preparedPages = new List<CaptureAutomationPage>(pages.Length);
            var originalPathsByOrdinal = new Dictionary<int, string>();
            var imageSettings = CaptureImageProcessingSettings.From(session.ScannerSettings);
            var blankPageSeparators = CaptureSessionSettings.UsesBlankPageSeparators(session.ScannerSettings);
            var blankPageOrdinals = new List<int>();
            var separatorBarcodes = new Dictionary<int, string>();
            var preparedCount = 0;
            foreach (var planned in plannedPages)
            {
                var page = planned.Page;
                await ProgressAsync(session,
                    processingCheckpoint is null ? "Preparing pages" : "Restoring source files",
                    page.FileName, preparedCount, plannedPages.Count,
                    processingClaim, cancellationToken);
                var originalPath = Path.Combine(temporaryRoot,
                    $"source-{page.Ordinal:D6}-{page.PageId:N}{TemporaryExtension(page.MediaType)}");
                var canEnhance = page.MediaType is "image/jpeg" or "image/png" or "image/tiff";
                var needsWorkingCopy = canEnhance;
                var temporaryPath = !needsWorkingCopy ? originalPath : Path.Combine(temporaryRoot,
                    $"{page.Ordinal:D6}-{page.PageId:N}{TemporaryExtension(page.MediaType)}");
                await using (var output = new FileStream(originalPath, FileMode.Create, FileAccess.Write,
                    FileShare.None, 131072, FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    var locator = new ArtifactStorageLocator(page.PageId, page.TenantId, page.StorageId, page.ObjectKey,
                        page.EncryptionKeyId, page.MediaType, page.FileName, page.PlaintextSizeBytes, page.PlaintextSha256);
                    await objectStore.CopyToAsync(page.TenantId, locator, output, cancellationToken);
                }
                originalPathsByOrdinal[page.Ordinal] = originalPath;
                if (processingCheckpoint is not null)
                {
                    preparedCount += 1;
                    continue;
                }
                if (page.MediaType.Equals("application/pdf", StringComparison.OrdinalIgnoreCase) && pdfRasterizer.Enabled)
                {
                    var rendered = await pdfRasterizer.RenderAsync(originalPath, temporaryRoot,
                        $"pdf-{page.Ordinal:D6}-{page.PageId:N}", cancellationToken);
                    var retained = 0;
                    foreach (var renderedPage in rendered)
                    {
                        var preparation = CaptureImageEnhancement.Prepare(
                            renderedPage.LocalPath, "image/png", planned.RotationDegrees, imageSettings);
                        if ((imageSettings.RemoveBlankPages || blankPageSeparators) && preparation.IsBlank) continue;
                        retained++;
                        // A separator within a multi-page PDF cannot safely split the immutable source PDF.
                        // Only accept it when the PDF itself contains a single page.
                        if (rendered.Count == 1 && !string.IsNullOrWhiteSpace(preparation.SeparatorBarcode))
                            separatorBarcodes[page.Ordinal] = preparation.SeparatorBarcode;
                        preparedPages.Add(new CaptureAutomationPage(page.Ordinal, page.FileName,
                            "image/png", renderedPage.LocalPath, renderedPage.PageNumber));
                    }
                    if (retained == 0) blankPageOrdinals.Add(page.Ordinal);
                    preparedCount += 1;
                    continue;
                }
                if (needsWorkingCopy)
                {
                    File.Copy(originalPath, temporaryPath, overwrite: true);
                    var preparation = CaptureImageEnhancement.Prepare(
                        temporaryPath, page.MediaType, planned.RotationDegrees, imageSettings);
                    if ((imageSettings.RemoveBlankPages || blankPageSeparators) && preparation.IsBlank)
                    {
                        blankPageOrdinals.Add(page.Ordinal);
                        preparedCount += 1;
                        continue;
                    }
                    if (!string.IsNullOrWhiteSpace(preparation.SeparatorBarcode))
                        separatorBarcodes[page.Ordinal] = preparation.SeparatorBarcode;
                }
                preparedPages.Add(new CaptureAutomationPage(page.Ordinal, page.FileName, page.MediaType, temporaryPath));
                preparedCount += 1;
            }

            CaptureAutomationOutcome initialOutcome;
            IReadOnlyList<CaptureDocumentCandidate> candidates;
            Dictionary<int, CaptureAutomationOutcome> candidateOutcomes;
            if (processingCheckpoint is null)
            {
                if (preparedPages.Count == 0)
                    throw new CaptureNeedsReviewException("OnlyBlankPagesDetected",
                        "Every captured page was detected as blank. Review the scanner feeder and blank-page sensitivity.",
                        0m, JsonSerializer.Serialize(new
                        {
                            reasonCode = "OnlyBlankPagesDetected",
                            blankPageOrdinals,
                            inkThresholdPercent = imageSettings.BlankPageInkThresholdPercent
                        }));

                await ProgressAsync(session, "OCR", "Reading pages and detecting separators", 0,
                    preparedPages.Count, processingClaim, cancellationToken);
                initialOutcome = await automation.ProcessAsync(session, preparedPages, cancellationToken);
                if (separatorBarcodes.Count > 0)
                    initialOutcome = initialOutcome with
                    {
                        PageResults = initialOutcome.PageResults.Select(page => separatorBarcodes.TryGetValue(page.Ordinal, out var value)
                            ? page with { Text = value + Environment.NewLine + page.Text }
                            : page).ToArray()
                    };
                var manualGroups = plannedPages
                    .Where(page => page.DocumentGroup is not null)
                    .ToDictionary(page => page.Page.Ordinal, page => page.DocumentGroup!.Value);
                var fixedPagesPerDocument = CaptureSessionSettings.FixedDocumentPageCount(session.ScannerSettings);
                var usesFixedBatching = manualGroups.Count == 0 &&
                    !CaptureSessionSettings.UsesSingleDocumentGrouping(session) && fixedPagesPerDocument is not null;
                var usesBlankPageSeparators = manualGroups.Count == 0 &&
                    !CaptureSessionSettings.UsesSingleDocumentGrouping(session) && fixedPagesPerDocument is null &&
                    blankPageSeparators;
                var hasIncompleteFixedBatch = usesFixedBatching &&
                    CaptureSessionSettings.RequiresCompleteFixedBatch(session.ScannerSettings) &&
                    initialOutcome.PageResults.Count % fixedPagesPerDocument!.Value != 0;
                var definitions = manualGroups.Count > 0
                    ? CaptureBatchSplitter.SplitByManualGroups(initialOutcome.PageResults, manualGroups)
                    : CaptureSessionSettings.UsesSingleDocumentGrouping(session)
                        ? CaptureBatchSplitter.SingleDocument(initialOutcome.PageResults)
                        : fixedPagesPerDocument is int fixedCount
                            ? CaptureBatchSplitter.SplitFixed(initialOutcome.PageResults, fixedCount)
                            : usesBlankPageSeparators
                                ? CaptureBatchSplitter.SplitOnBlankPages(initialOutcome.PageResults, blankPageOrdinals)
                            : CaptureBatchSplitter.Split(initialOutcome.PageResults);
                if (definitions.Count == 0)
                    throw new CaptureNeedsReviewException("NoDocumentPages", "The capture batch contains only separator pages.",
                        0m, JsonSerializer.Serialize(new { reasonCode = "NoDocumentPages" }));

                foreach (var definition in definitions)
                {
                    var directedType = definition.Directives.DocumentType;
                    if (!string.IsNullOrWhiteSpace(directedType) && !eligibleDocumentTypes.Any(type =>
                        string.Equals(directedType, type.TypeCode, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(directedType, type.Name, StringComparison.OrdinalIgnoreCase)))
                        throw new CaptureNeedsReviewException("SeparatorDocumentTypeMismatch",
                            $"Separator requested Document Type '{directedType}', but the capture profile is governed by " +
                            $"the eligible room Document Types.", definition.Confidence,
                            JsonSerializer.Serialize(new
                            {
                                reasonCode = "SeparatorDocumentTypeMismatch",
                                candidateOrdinal = definition.Ordinal,
                                requestedDocumentType = directedType,
                                eligibleDocumentTypes = eligibleDocumentTypes.Select(type => type.TypeCode)
                            }));
                }

                await ProgressAsync(session, "Separating", "Building detected documents", 0, preparedPages.Count,
                    processingClaim, cancellationToken);
                candidates = await capture.SaveCandidatesAsync(
                    session.TenantId, session.SessionId, definitions, processingClaim, cancellationToken);
                var preparedByOrdinal = preparedPages.GroupBy(page => page.Ordinal)
                    .ToDictionary(group => group.Key, group => group.OrderBy(page => page.SubPageOrdinal).ToArray());
                candidateOutcomes = new Dictionary<int, CaptureAutomationOutcome>();
                var ocrCandidateCount = 0;
                foreach (var candidate in candidates)
                {
                    await ProgressAsync(session, "OCR", $"Document {candidate.Ordinal}", ocrCandidateCount,
                        candidates.Count, processingClaim, cancellationToken);
                    var candidatePrepared = candidate.PageOrdinals.SelectMany(ordinal => preparedByOrdinal[ordinal]).ToArray();
                    var outcome = candidates.Count == 1
                        ? initialOutcome
                        : await automation.ProcessAsync(session, candidatePrepared, cancellationToken);
                    candidateOutcomes[candidate.Ordinal] = outcome;
                    ocrCandidateCount += 1;
                }
                processingCheckpoint = await SaveProcessingCheckpointAsync(
                    session, initialOutcome, candidateOutcomes, processingClaim, cancellationToken);
                if (hasIncompleteFixedBatch && !session.ReviewApproved)
                    throw new CaptureNeedsReviewException("IncompleteFixedPageBatch",
                        $"The batch contains {initialOutcome.PageResults.Count} included pages, which is not divisible by the configured {fixedPagesPerDocument!.Value} pages per document.",
                        initialOutcome.Confidence, JsonSerializer.Serialize(new
                        {
                            reasonCode = "IncompleteFixedPageBatch",
                            includedPageCount = initialOutcome.PageResults.Count,
                            pagesPerDocument = fixedPagesPerDocument.Value,
                            finalDocumentPageCount = initialOutcome.PageResults.Count % fixedPagesPerDocument.Value
                        }));
            }
            else
            {
                await ProgressAsync(session, "Resuming review", "Reusing completed OCR and document separation", 0,
                    processingCheckpoint.CandidateResults.Count, processingClaim, cancellationToken);
                candidates = await capture.ListCandidatesAsync(session.TenantId, session.SessionId, cancellationToken);
                candidateOutcomes = await RestoreProcessingCheckpointAsync(
                    session, processingCheckpoint, temporaryRoot, cancellationToken);
                if (candidates.Count == 0 || candidates.Any(candidate => !candidateOutcomes.ContainsKey(candidate.Ordinal)))
                    throw new CaptureStateException("Capture processing checkpoint does not match the reviewed document candidates.");
                initialOutcome = new(true, processingCheckpoint.InitialConfidence, false, "PersistedCheckpoint",
                    processingCheckpoint.InitialResultJson,
                    processingCheckpoint.CandidateResults.SelectMany(item => item.PageResults)
                        .GroupBy(item => item.Ordinal).Select(group => group.First()).OrderBy(item => item.Ordinal).ToArray(), []);
            }

            IReadOnlyList<CaptureAutomationPage> AiPages(CaptureDocumentCandidate candidate) =>
                preparedPages.Count > 0
                    ? preparedPages.Where(page => candidate.PageOrdinals.Contains(page.Ordinal)).ToArray()
                    : pages.Where(page => candidate.PageOrdinals.Contains(page.Ordinal))
                        .Select(page => new CaptureAutomationPage(page.Ordinal, page.FileName, page.MediaType,
                            originalPathsByOrdinal[page.Ordinal])).ToArray();

            async ValueTask<string> InferAi(CaptureDocumentCandidate candidate, CaptureAiCapability capability)
            {
                await ProgressAsync(session, capability == CaptureAiCapability.ClassifyDocument ? "AI classification" : "AI field extraction",
                    $"Document {candidate.Ordinal}: waiting for the configured AI provider",
                    0, candidates.Count, processingClaim, cancellationToken);
                try
                {
                    return await automaticAi.InferAutomaticAsync(session, candidate, capability, AiPages(candidate),
                        eligibleDocumentTypes, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (CaptureAiProviderException exception)
                {
                    throw new CaptureNeedsReviewException(exception.ErrorCode,
                        $"Automatic AI could not finish. {exception.Message} You can complete review manually.",
                        0m, JsonSerializer.Serialize(new { provider = "AutomaticAI", reasonCode = exception.ErrorCode }));
                }
                catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException or
                    HttpRequestException or OperationCanceledException or JsonException or ArgumentException)
                {
                    throw new CaptureNeedsReviewException("AutomaticAiUnavailable",
                        "Automatic AI could not finish. Check the provider, timeout, and page limits, or complete review manually.",
                        0m, JsonSerializer.Serialize(new { provider = "AutomaticAI", reasonCode = "AutomaticAiUnavailable" }));
                }
            }

            var candidateTypes = new Dictionary<int, DocumentTypeDefinition>();
            var candidateClassifications = new Dictionary<int, CaptureDocumentTypeClassification>();
            var classifiedCount = 0;
            foreach (var candidate in candidates)
            {
                await ProgressAsync(session, "Classifying", $"Document {candidate.Ordinal}", classifiedCount,
                    candidates.Count, processingClaim, cancellationToken);
                CaptureDocumentTypeClassification classification;
                if (candidate.DocumentTypeId is Guid persistedTypeId &&
                    candidate.DocumentTypeRowVersion is long persistedRowVersion &&
                    eligibleTypesById.TryGetValue(persistedTypeId, out var persistedType) &&
                    persistedType.RowVersion == persistedRowVersion)
                {
                    classification = new(persistedTypeId, persistedRowVersion,
                        candidate.ClassificationConfidence ?? 1m, "PersistedReview",
                        candidate.ClassificationResultJson ?? JsonSerializer.Serialize(new { source = "PersistedReview" }));
                }
                else if (aiClassification && !session.ReviewApproved)
                {
                    var json = await InferAi(candidate, CaptureAiCapability.ClassifyDocument);
                    try { classification = CaptureAutomaticAi.Classify(json, eligibleDocumentTypes, candidate.Directives.DocumentType); }
                    catch (Exception exception) when (exception is InvalidDataException or JsonException or InvalidOperationException or FormatException)
                    {
                        throw new CaptureNeedsReviewException("AutomaticAiClassificationInvalid",
                            "AI could not select a valid governed Document Type. Select the type in review.", 0m,
                            JsonSerializer.Serialize(new { provider = "AutomaticAI", reasonCode = "AutomaticAiClassificationInvalid" }));
                    }
                    await capture.RecordCandidateClassificationFromJobAsync(session.TenantId, session.SessionId,
                        candidate.Ordinal, classification.DocumentTypeId, classification.RowVersion,
                        classification.Confidence, classification.ResultJson, processingClaim, cancellationToken);
                }
                else if (mixedDocumentTypes)
                {
                    classification = CaptureDocumentTypeClassifier.Classify(eligibleDocumentTypes,
                        candidateOutcomes[candidate.Ordinal].PageResults,
                        candidate.Directives.DocumentType, session.DocumentTypeId);
                    await capture.RecordCandidateClassificationFromJobAsync(session.TenantId, session.SessionId,
                        candidate.Ordinal, classification.DocumentTypeId, classification.RowVersion,
                        classification.Confidence, classification.ResultJson, processingClaim, cancellationToken);
                }
                else
                {
                    classification = new(documentType.DocumentTypeId, documentType.RowVersion, 1m,
                        "CaptureProfile", JsonSerializer.Serialize(new
                        {
                            source = "CaptureProfile",
                            documentTypeId = documentType.DocumentTypeId,
                            documentType.TypeCode,
                            confidence = 1m
                        }));
                    if (candidate.DocumentTypeId is null && candidate.Status != CaptureCandidateStatus.Completed)
                        await capture.RecordCandidateClassificationFromJobAsync(session.TenantId, session.SessionId,
                            candidate.Ordinal, classification.DocumentTypeId, classification.RowVersion,
                            classification.Confidence, classification.ResultJson, processingClaim, cancellationToken);
                }
                candidateTypes[candidate.Ordinal] = eligibleTypesById[classification.DocumentTypeId];
                candidateClassifications[candidate.Ordinal] = classification;
                classifiedCount += 1;
            }

            var extractions = new Dictionary<int, CaptureFieldExtractionOutcome>();
            var pendingExtractions = candidates.Count(candidate => candidate.Status != CaptureCandidateStatus.Completed);
            var extractedCount = 0;
            foreach (var candidate in candidates.Where(candidate => candidate.Status != CaptureCandidateStatus.Completed))
            {
                var outcome = candidateOutcomes[candidate.Ordinal];
                var separatorMetadata = candidate.Directives.Values
                    .Where(item => !item.Key.Equals("DocumentType", StringComparison.OrdinalIgnoreCase) &&
                        !item.Key.Equals("Profile", StringComparison.OrdinalIgnoreCase))
                    .ToDictionary(item => item.Key, item => (string?)JsonSerializer.Serialize(item.Value),
                        StringComparer.OrdinalIgnoreCase);
                foreach (var item in candidate.MetadataOverrides) separatorMetadata[item.Key] = item.Value;
                var candidateType = candidateTypes[candidate.Ordinal];
                CaptureFieldExtractionOutcome extraction;
                if (candidate.ExtractionResultJson is not null)
                {
                    await ProgressAsync(session, "Validating reviewed fields", $"Document {candidate.Ordinal}",
                        extractedCount, pendingExtractions, processingClaim, cancellationToken);
                    var reviewedMetadata = new Dictionary<string, string?>(candidate.ExtractedMetadata,
                        StringComparer.OrdinalIgnoreCase);
                    foreach (var item in candidate.MetadataOverrides) reviewedMetadata[item.Key] = item.Value;
                    string? validationError = null;
                    try
                    {
                        _ = DocumentMetadataValueValidator.Validate(candidateType,
                            reviewedMetadata.Select(item => new DocumentMetadataInput(item.Key, item.Value)).ToArray());
                    }
                    catch (DocumentMetadataValidationException exception)
                    {
                        validationError = exception.Message;
                    }
                    extraction = new(reviewedMetadata, [], candidate.ExtractionConfidence ?? 1m,
                        validationError is not null, validationError, candidate.ExtractionResultJson);
                }
                else
                {
                    await ProgressAsync(session, "Extracting index fields", $"Document {candidate.Ordinal}",
                        extractedCount, pendingExtractions, processingClaim, cancellationToken);
                    var extractionPages = CaptureSessionSettings.UsesOcrMetadata(session.ScannerSettings)
                        ? outcome.PageResults
                        : Array.Empty<CaptureOcrPageResult>();
                    if (aiExtraction && !session.ReviewApproved)
                    {
                        var json = await InferAi(candidate with { DocumentTypeId = candidateType.DocumentTypeId }, CaptureAiCapability.ExtractMetadata);
                        try { extraction = CaptureAutomaticAi.Extract(json, candidateType, session.DefaultMetadata, separatorMetadata); }
                        catch (Exception exception) when (exception is InvalidDataException or JsonException or InvalidOperationException or FormatException)
                        {
                            throw new CaptureNeedsReviewException("AutomaticAiMetadataInvalid",
                                "AI returned invalid field suggestions. Complete the index fields in review.", 0m,
                                JsonSerializer.Serialize(new { provider = "AutomaticAI", reasonCode = "AutomaticAiMetadataInvalid" }));
                        }
                    }
                    else extraction = await fieldExtraction.ExtractAsync(candidateType, extractionPages,
                        session.DefaultMetadata, separatorMetadata, cancellationToken);
                    await capture.RecordCandidateExtractionFromJobAsync(session.TenantId, session.SessionId,
                        candidate.Ordinal, extraction.Metadata, extraction.Confidence, extraction.ResultJson,
                        candidateType.DocumentTypeId, candidateType.TypeCode, processingClaim, cancellationToken);
                }
                extractions[candidate.Ordinal] = extraction;
                extractedCount += 1;
            }

            if (!session.ReviewApproved && CaptureSessionSettings.RequiresMetadataConfirmation(session.ScannerSettings))
            {
                var mode = CaptureSessionSettings.MetadataMode(session.ScannerSettings);
                var reason = mode == CaptureMetadataPopulationMode.Manual
                    ? "ManualIndexingRequired"
                    : "AssistedIndexingConfirmationRequired";
                throw new CaptureNeedsReviewException(reason,
                    mode == CaptureMetadataPopulationMode.Manual
                        ? "Enter and validate the index fields before document creation."
                        : "Confirm the proposed index fields before document creation.",
                    1m, JsonSerializer.Serialize(new { metadataPopulationMode = mode.ToString(), requiresReview = true }));
            }

            var classificationThreshold = CaptureDocumentTypeClassificationSettings.Threshold(session.ScannerSettings);
            var lowClassification = candidates.FirstOrDefault(candidate => candidate.Status != CaptureCandidateStatus.Completed &&
                mixedDocumentTypes && !session.ReviewApproved &&
                candidateClassifications[candidate.Ordinal].Confidence < classificationThreshold);
            if (lowClassification is not null)
            {
                var result = candidateClassifications[lowClassification.Ordinal];
                throw new CaptureNeedsReviewException("DocumentTypeClassificationBelowThreshold",
                    $"Candidate {lowClassification.Ordinal} Document Type classification confidence " +
                    $"{result.Confidence:0.0000} is below {classificationThreshold:0.0000}.",
                    result.Confidence, result.ResultJson);
            }

            var invalidExtraction = extractions.FirstOrDefault(item => item.Value.HasValidationErrors);
            if (invalidExtraction.Value is not null)
                throw new CaptureNeedsReviewException("MetadataValidationFailed",
                    $"Candidate {invalidExtraction.Key} requires metadata correction: " +
                    invalidExtraction.Value.ValidationError, invalidExtraction.Value.Confidence,
                    invalidExtraction.Value.ResultJson);

            var ocrConfidenceControlsAutomation = CaptureSessionSettings.UsesOcrMetadata(session.ScannerSettings) ||
                CaptureSessionSettings.UsesMixedDocumentTypes(session.ScannerSettings) && !aiClassification;
            var lowOcr = candidates.FirstOrDefault(candidate => ocrConfidenceControlsAutomation &&
                candidate.Status != CaptureCandidateStatus.Completed &&
                CaptureAutomationPolicy.RequiresReview(candidateOutcomes[candidate.Ordinal].Confidence,
                    session.AutomaticProcessingThreshold, session.ReviewApproved));
            if (lowOcr is not null)
                throw new CaptureNeedsReviewException("CandidateOcrConfidenceBelowThreshold",
                    $"Candidate {lowOcr.Ordinal} OCR confidence " +
                    $"{candidateOutcomes[lowOcr.Ordinal].Confidence:0.0000} is below the profile threshold " +
                    $"{session.AutomaticProcessingThreshold:0.0000}.", candidateOutcomes[lowOcr.Ordinal].Confidence,
                    candidateOutcomes[lowOcr.Ordinal].ResultJson);

            var lowAi = extractions.FirstOrDefault(item => aiExtraction &&
                CaptureAutomationPolicy.RequiresReview(item.Value.Confidence, session.AutomaticProcessingThreshold, session.ReviewApproved));
            if (lowAi.Value is not null)
                throw new CaptureNeedsReviewException("AutomaticAiConfidenceBelowThreshold",
                    $"Document {lowAi.Key} AI field confidence is below the profile threshold.",
                    lowAi.Value.Confidence, lowAi.Value.ResultJson);

            var lowField = extractions.SelectMany(item => item.Value.Proposals
                    .Where(proposal => proposal.Source == "OcrLabelValue" && proposal.Error is null)
                    .Select(proposal => new { CandidateOrdinal = item.Key, Proposal = proposal }))
                .FirstOrDefault(item => CaptureAutomationPolicy.RequiresReview(item.Proposal.Confidence,
                    session.AutomaticProcessingThreshold, session.ReviewApproved));
            if (lowField is not null)
                throw new CaptureNeedsReviewException("FieldConfidenceBelowThreshold",
                    $"Candidate {lowField.CandidateOrdinal} field '{lowField.Proposal.FieldKey}' confidence " +
                    $"{lowField.Proposal.Confidence:0.0000} is below the profile threshold " +
                    $"{session.AutomaticProcessingThreshold:0.0000}.", lowField.Proposal.Confidence,
                    extractions[lowField.CandidateOrdinal].ResultJson);

            await capture.RecordAutomationResultAsync(session.TenantId, session.SessionId,
                initialOutcome.Confidence, initialOutcome.ResultJson, processingClaim, cancellationToken);
            var pagesByOrdinal = pages.ToDictionary(page => page.Ordinal);
            var documentIds = new List<Guid>(candidates.Count);

            await ProgressAsync(session, "Validating", "Checking confidence, metadata, and routing", 0,
                candidates.Count, processingClaim, cancellationToken);
            var createdCount = 0;
            foreach (var candidate in candidates)
            {
                await ProgressAsync(session, "Creating documents", $"Document {candidate.Ordinal}", createdCount,
                    candidates.Count, processingClaim, cancellationToken);
                var candidateType = candidateTypes[candidate.Ordinal];
                var workflowSelection = workflowSelections[candidateType.DocumentTypeId];
                var documentName = CaptureDocumentNaming.Resolve(session.DocumentNamePattern, session,
                    candidate.PageOrdinals.Count, candidate.Ordinal);
                var candidateOutcome = candidateOutcomes[candidate.Ordinal];
                if (candidates.Count > 1 && !session.DocumentNamePattern.Contains("{candidate}", StringComparison.OrdinalIgnoreCase))
                    documentName = $"{documentName} - {candidate.Ordinal:D3}";
                if (candidate.Status == CaptureCandidateStatus.Completed && candidate.DocumentId is Guid completedId)
                {
                    if (RequiresDurableText(session.ScannerSettings))
                    {
                        var completedManifest = await documents.GetManifestAsync(
                            session.TenantId, completedId, cancellationToken: cancellationToken)
                            ?? throw new CaptureStateException(
                                $"Completed capture document '{completedId}' no longer exists.");
                        await IndexFullTextAsync(session, candidate, candidateOutcome, completedManifest,
                            processingClaim, cancellationToken);
                    }
                    await StartWorkflowAsync(session, workflowSelection, candidateType.DocumentTypeId,
                        completedId, documentName, cancellationToken);
                    documentIds.Add(completedId);
                    createdCount += 1;
                    continue;
                }
                var recovered = await capture.FindFinalizedDocumentAsync(
                    session.TenantId, session.SessionId, candidate.Ordinal, cancellationToken);
                if (recovered is Guid recoveredId)
                {
                    if (RequiresDurableText(session.ScannerSettings))
                    {
                        var recoveredManifest = await documents.GetManifestAsync(
                            session.TenantId, recoveredId, cancellationToken: cancellationToken)
                            ?? throw new CaptureStateException(
                                $"Recovered capture document '{recoveredId}' no longer exists.");
                        await IndexFullTextAsync(session, candidate, candidateOutcome, recoveredManifest,
                            processingClaim, cancellationToken);
                    }
                    await capture.CompleteCandidateAsync(
                        session.TenantId, session.SessionId, candidate.Ordinal, recoveredId,
                        processingClaim, cancellationToken);
                    await StartWorkflowAsync(session, workflowSelection, candidateType.DocumentTypeId,
                        recoveredId, documentName, cancellationToken);
                    documentIds.Add(recoveredId);
                    createdCount += 1;
                    continue;
                }
                var sourceOrdinals = CaptureSourceArtifactPlanner.SourceOrdinals(candidate.PageOrdinals);
                if (candidateType.MaximumDocumentSizeBytes is long candidateMaximum &&
                    sourceOrdinals.Sum(ordinal => pagesByOrdinal[ordinal].PlaintextSizeBytes) > candidateMaximum)
                    throw new CaptureNeedsReviewException("CandidateDocumentSizeExceeded",
                        $"Candidate {candidate.Ordinal} exceeds the '{candidateType.Name}' size limit.",
                        candidateClassifications[candidate.Ordinal].Confidence,
                        candidateClassifications[candidate.Ordinal].ResultJson);
                var classification = BuildClassification(candidateType, extractions[candidate.Ordinal].Metadata);
                Guid? destinationFolderId;
                IReadOnlyList<string> destinationSegments;
                try
                {
                    destinationSegments = CaptureDestinationPath.Resolve(
                        session.DestinationPathPattern, extractions[candidate.Ordinal].Metadata);
                    var destination = await workspace.FindOrCreateFolderPathAsync(new ResolveRepositoryFolderPathCommand(
                        session.TenantId, session.RoomId, session.FolderId, destinationSegments, session.InitiatedBy),
                        cancellationToken);
                    destinationFolderId = destination?.FolderId ?? session.FolderId;
                }
                catch (ArgumentException exception)
                {
                    throw new CaptureNeedsReviewException("DestinationMetadataMissing", exception.Message,
                        extractions[candidate.Ordinal].Confidence, extractions[candidate.Ordinal].ResultJson);
                }
                var streams = new List<FileStream>(sourceOrdinals.Count + candidateOutcome.DerivedArtifacts.Count);
                try
                {
                    var artifacts = new List<DocumentArtifactUpload>(streams.Capacity);
                    for (var index = 0; index < sourceOrdinals.Count; index++)
                    {
                        var page = pagesByOrdinal[sourceOrdinals[index]];
                        var input = OpenRead(originalPathsByOrdinal[page.Ordinal]);
                        streams.Add(input);
                        artifacts.Add(new DocumentArtifactUpload(input, page.FileName, page.MediaType,
                            DocumentArtifactType.Original, index + 1, index));
                    }
                    foreach (var derived in candidateOutcome.DerivedArtifacts)
                    {
                        var input = OpenRead(derived.LocalPath);
                        streams.Add(input);
                        artifacts.Add(new DocumentArtifactUpload(input, derived.FileName, derived.MediaType,
                            derived.ArtifactType, null, derived.Ordinal));
                    }

                    var manifest = await documents.CreateAsync(new CreateDocumentContentCommand(
                        session.TenantId, session.RoomId, null, documentName,
                        CaptureDocumentMarker.Create(session.SessionId, candidate.Ordinal), session.InitiatedBy,
                        artifacts, destinationFolderId, Classification: classification,
                        WorkflowSelection: workflowSelection, ProcessingClaim: processingClaim),
                        cancellationToken);
                    if (RequiresDurableText(session.ScannerSettings))
                        await IndexFullTextAsync(
                            session, candidate, candidateOutcome, manifest, processingClaim, cancellationToken);
                    documentIds.Add(manifest.Document.DocumentId);

                    await StartWorkflowAsync(session, workflowSelection, candidateType.DocumentTypeId,
                        manifest.Document.DocumentId, manifest.Document.Name, cancellationToken);
                    createdCount += 1;
                }
                finally
                {
                    foreach (var stream in streams) await stream.DisposeAsync();
                }
            }
            return documentIds;
        }
        finally
        {
            if (Directory.Exists(temporaryRoot)) Directory.Delete(temporaryRoot, recursive: true);
        }
    }

    private async ValueTask<CaptureProcessingCheckpoint> SaveProcessingCheckpointAsync(
        CaptureSession session,
        CaptureAutomationOutcome initialOutcome,
        IReadOnlyDictionary<int, CaptureAutomationOutcome> candidateOutcomes,
        DocumentProcessingWriteClaim processingClaim,
        CancellationToken cancellationToken)
    {
        var existing = await capture.FindProcessingCheckpointAsync(
            session.TenantId, session.SessionId, cancellationToken);
        if (existing is not null) return existing;

        var storedArtifacts = new List<CaptureProcessingArtifact>();
        try
        {
            foreach (var item in candidateOutcomes.OrderBy(item => item.Key))
            {
                foreach (var derived in item.Value.DerivedArtifacts.OrderBy(artifact => artifact.Ordinal))
                {
                    var objectId = Guid.NewGuid();
                    var objectKey = CaptureObjectKey.CreateProcessingArtifact(
                        session.TenantId, session.SessionId, objectId);
                    await using var source = OpenRead(derived.LocalPath);
                    var stored = await objectStore.PutAsync(session.TenantId, objectKey, source, cancellationToken);
                    storedArtifacts.Add(new(stored.ObjectId, session.TenantId, session.SessionId, item.Key,
                        derived.ArtifactType.ToString(), derived.Ordinal, derived.FileName, derived.MediaType,
                        stored.StorageId, stored.ObjectKey, stored.EncryptionKeyId, stored.PlaintextSizeBytes,
                        stored.CiphertextSizeBytes, stored.PlaintextSha256, DateTimeOffset.UtcNow));
                }
            }

            var results = candidateOutcomes.OrderBy(item => item.Key).Select(item =>
                new CaptureProcessingCandidateResult(item.Key, item.Value.Applied, item.Value.Confidence,
                    item.Value.RequiresReview, item.Value.ReasonCode, item.Value.ResultJson,
                    item.Value.PageResults)).ToArray();
            return await capture.SaveProcessingCheckpointAsync(new(session.TenantId, session.SessionId,
                initialOutcome.Confidence, initialOutcome.ResultJson, results, storedArtifacts, processingClaim),
                cancellationToken);
        }
        catch
        {
            foreach (var artifact in storedArtifacts)
            {
                try { await objectStore.DeleteAsync(session.TenantId, artifact.ObjectKey, CancellationToken.None); }
                catch { /* Capture staging reconciliation handles orphaned encrypted objects. */ }
            }
            throw;
        }
    }

    private async ValueTask<Dictionary<int, CaptureAutomationOutcome>> RestoreProcessingCheckpointAsync(
        CaptureSession session,
        CaptureProcessingCheckpoint checkpoint,
        string temporaryRoot,
        CancellationToken cancellationToken)
    {
        var outcomes = new Dictionary<int, CaptureAutomationOutcome>();
        foreach (var result in checkpoint.CandidateResults.OrderBy(item => item.CandidateOrdinal))
        {
            var derived = new List<CaptureDerivedArtifact>();
            foreach (var artifact in checkpoint.Artifacts
                         .Where(item => item.CandidateOrdinal == result.CandidateOrdinal)
                         .OrderBy(item => item.Ordinal))
            {
                if (!Enum.TryParse<DocumentArtifactType>(artifact.ArtifactType, out var artifactType))
                    throw new CaptureStateException(
                        $"Capture processing checkpoint artifact type '{artifact.ArtifactType}' is invalid.");
                var extension = Path.GetExtension(artifact.FileName);
                var localPath = Path.Combine(temporaryRoot,
                    $"checkpoint-{result.CandidateOrdinal:D6}-{artifact.Ordinal:D6}-{artifact.ArtifactId:N}{extension}");
                await using (var output = new FileStream(localPath, FileMode.Create, FileAccess.Write,
                    FileShare.None, 131072, FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    var locator = new ArtifactStorageLocator(artifact.ArtifactId, artifact.TenantId,
                        artifact.StorageId, artifact.ObjectKey, artifact.EncryptionKeyId, artifact.MediaType,
                        artifact.FileName, artifact.PlaintextSizeBytes, artifact.PlaintextSha256);
                    await objectStore.CopyToAsync(session.TenantId, locator, output, cancellationToken);
                }
                derived.Add(new(localPath, artifact.FileName, artifact.MediaType, artifactType, artifact.Ordinal));
            }
            outcomes[result.CandidateOrdinal] = new(result.Applied, result.Confidence, false,
                "PersistedCheckpoint", result.ResultJson, result.PageResults, derived);
        }
        return outcomes;
    }

    private ValueTask ProgressAsync(
        CaptureSession session, string stage, string? currentItem, int completed, int total,
        DocumentProcessingWriteClaim processingClaim,
        CancellationToken cancellationToken) =>
        capture.UpdateProcessingProgressAsync(session.TenantId, session.SessionId, stage, currentItem,
            completed, total, processingClaim, cancellationToken);

    private async ValueTask IndexFullTextAsync(
        CaptureSession session,
        CaptureDocumentCandidate candidate,
        CaptureAutomationOutcome outcome,
        DocumentManifest manifest,
        DocumentProcessingWriteClaim processingClaim,
        CancellationToken cancellationToken)
    {
        var byOrdinal = outcome.PageResults.ToDictionary(page => page.Ordinal);
        var pages = candidate.PageOrdinals.Select((ordinal, index) =>
                new DocumentFullTextPage(index + 1, byOrdinal.GetValueOrDefault(ordinal)?.Text ?? string.Empty))
            .ToArray();
        await fullText.ReplaceAsync(new ReplaceDocumentFullTextCommand(
            session.TenantId, session.RoomId, manifest.Document.DocumentId, manifest.Version.VersionId, pages,
            session.SessionId, processingClaim),
            cancellationToken);
        if (CaptureSessionSettings.AiPolicy(session.ScannerSettings).CreateSemanticIndex)
        {
            var modelId = aiOptions.Value.EmbeddingModelId;
            var existing = await semanticIndex.FindStatusAsync(session.TenantId, manifest.Document.DocumentId,
                manifest.Version.VersionId, cancellationToken);
            if (existing?.Status == "Ready" && existing.EmbeddingModelId == modelId) return;
            var jobId = DeterministicSemanticJobId(manifest.Document.DocumentId, manifest.Version.VersionId, modelId);
            await semanticIndex.MarkQueuedFromCaptureJobAsync(
                session.TenantId, session.RoomId, manifest.Document.DocumentId,
                manifest.Version.VersionId, modelId, session.SessionId, processingClaim, cancellationToken);
            await jobs.EnqueueFromJobAsync(new DocumentProcessingJob(
                jobId, session.TenantId, session.InitiatedBy,
                DocumentJobType.BuildDocumentSemanticIndex, manifest.Document.DocumentId.ToString("N"), null,
                new Dictionary<string, string>
                {
                    [DocumentAiJobMetadata.DocumentId] = manifest.Document.DocumentId.ToString(),
                    [DocumentAiJobMetadata.VersionId] = manifest.Version.VersionId.ToString(),
                    [DocumentAiJobMetadata.RoomId] = session.RoomId.ToString()
                }, DateTimeOffset.UtcNow, Priority: 180), processingClaim, cancellationToken);
        }
    }

    private static bool RequiresDurableText(IReadOnlyDictionary<string, string> settings) =>
        CaptureSessionSettings.ContentSearch(settings) == CaptureContentSearchMode.Repository ||
        CaptureSessionSettings.AiPolicy(settings).CreateSemanticIndex;

    private static Guid DeterministicSemanticJobId(Guid documentId, Guid versionId, string modelId)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"semantic-index:{documentId:N}:{versionId:N}:{modelId}"));
        return new Guid(hash[..16]);
    }

    private static bool TrySessionId(DocumentProcessingJob job, out Guid sessionId) =>
        job.Metadata.TryGetValue("captureSessionId", out var value) && Guid.TryParse(value, out sessionId)
        || Guid.TryParse(job.SourceObjectKey, out sessionId);

    private static string Sha256(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    private static string TemporaryExtension(string mediaType) => mediaType.ToLowerInvariant() switch
    {
        "image/jpeg" => ".jpg",
        "image/png" => ".png",
        "image/tiff" => ".tif",
        "application/pdf" => ".pdf",
        "message/rfc822" => ".eml",
        "application/vnd.ms-outlook" => ".msg",
        _ => ".bin"
    };

    private static FileStream OpenRead(string path) => new(
        path, FileMode.Open, FileAccess.Read, FileShare.Read, 131072,
        FileOptions.Asynchronous | FileOptions.SequentialScan);

    private static CommitDocumentClassification BuildClassification(
        DocumentTypeDefinition documentType,
        IReadOnlyDictionary<string, string?> metadataValues)
    {
        var metadata = DocumentMetadataValueValidator.Validate(documentType,
            metadataValues.Select(item => new DocumentMetadataInput(item.Key, item.Value)).ToArray());
        return new CommitDocumentClassification(
            documentType.DocumentTypeId, documentType.TypeCode, documentType.Name, documentType.RowVersion,
            metadata.Select(item => new CommitDocumentMetadataValue(
                item.FieldId, item.FieldKey, item.Label, item.FieldType.ToString(), item.ValueJson,
                item.IsSearchable, item.IsSensitive, item.UniquenessScope.ToString(),
                item.UniquenessScope == DocumentFieldUniquenessScope.None || item.NormalizedValue is null
                    ? null : Sha256(item.NormalizedValue))).ToArray());
    }

    private async ValueTask StartWorkflowAsync(
        CaptureSession session,
        CommitDocumentWorkflowSelection? workflowSelection,
        Guid documentTypeId,
        Guid documentId,
        string documentName,
        CancellationToken cancellationToken)
    {
        if (workflowSelection is null) return;
        var start = new StartDocumentWorkflowCommand(session.TenantId, session.RoomId,
            documentId, documentName, documentTypeId,
            session.InitiatedBy, WorkflowStartSource.DocumentCreated);
        await workflowRuntime.QueueDocumentCreatedStartAsync(start, cancellationToken);
        try { await workflowRuntime.StartForDocumentAsync(start, cancellationToken); }
        catch (Exception exception)
        {
            logger.LogWarning(
                "Immediate workflow start failed for captured document {DocumentId} with {ErrorType}; durable dispatch will retry.",
                documentId, exception.GetType().Name);
        }
    }

    private static DocumentProcessingResult Succeeded(DocumentProcessingJob job, Guid documentId) =>
        Succeeded(job, [documentId]);

    private static DocumentProcessingResult Succeeded(DocumentProcessingJob job, IReadOnlyList<Guid> documentIds) =>
        new(job.JobId, job.TenantId, job.JobType, true, $"Created {documentIds.Count} captured document(s)",
            string.Join(',', documentIds),
            null, null, DateTimeOffset.UtcNow);

    private static DocumentProcessingResult Failed(DocumentProcessingJob job, string code, string message) =>
        new(job.JobId, job.TenantId, job.JobType, false, "Capture processing failed", null,
            code, message, DateTimeOffset.UtcNow);

    private static DocumentProcessingResult ReviewRequired(
        DocumentProcessingJob job, Guid sessionId, CaptureNeedsReviewException exception) =>
        ReviewRequired(job, sessionId, exception.ReasonCode, exception.Message);

    private static DocumentProcessingResult ReviewRequired(
        DocumentProcessingJob job, Guid sessionId, string reasonCode, string message) =>
        new(job.JobId, job.TenantId, job.JobType, true, "Capture routed to the exception queue",
            sessionId.ToString(), reasonCode, message, DateTimeOffset.UtcNow);
}

public static class CaptureSourceArtifactPlanner
{
    public static IReadOnlyList<int> SourceOrdinals(IReadOnlyList<int> ocrPageOrdinals) =>
        ocrPageOrdinals.Distinct().ToArray();
}
