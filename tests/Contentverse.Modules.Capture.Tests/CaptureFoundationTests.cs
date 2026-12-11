using Contentverse.Modules.Capture;
using Contentverse.Modules.DocumentTypes;
using Contentverse.Modules.Audit;
using Contentverse.Modules.Repository;
using Contentverse.Capture.Agent;
using Contentverse.Worker.BatchScanning;
using Microsoft.Extensions.Logging.Abstractions;
using ZXing;
using ZXing.QrCode;

namespace Contentverse.Modules.Capture.Tests;

public sealed class CaptureFoundationTests
{
    [Fact]
    public void Ai_job_page_ordinals_are_strict_and_deduplicated_by_contract()
    {
        Assert.Equal([1, 3, 20], CaptureAiJobMetadata.ParsePageOrdinals("1,3,20"));
        Assert.Throws<ArgumentException>(() => CaptureAiJobMetadata.ParsePageOrdinals("1,1"));
        Assert.Throws<ArgumentException>(() => CaptureAiJobMetadata.ParsePageOrdinals("0,2"));
        Assert.Throws<ArgumentException>(() => CaptureAiJobMetadata.ParsePageOrdinals("1,nope"));
    }

    [Fact]
    public void Ai_classification_result_requires_a_valid_identifier_and_bounded_confidence()
    {
        var id = Guid.NewGuid();
        var parsed = CaptureAiResultParser.ParseClassification(
            $$"""{"documentTypeId":"{{id}}","documentTypeCode":"Invoice","confidence":0.91,"reasoning":"Invoice number and total found."}""");

        Assert.Equal(id, parsed.DocumentTypeId);
        Assert.Equal("Invoice", parsed.DocumentTypeCode);
        Assert.Equal(0.91m, parsed.Confidence);
        Assert.Throws<InvalidDataException>(() => CaptureAiResultParser.ParseClassification(
            """{"documentTypeId":"not-a-guid","confidence":0.8}"""));
        Assert.Throws<InvalidDataException>(() => CaptureAiResultParser.ParseClassification(
            """{"documentTypeId":null,"confidence":1.1}"""));
    }

    [Fact]
    public void Ai_metadata_result_preserves_typed_json_for_field_validation()
    {
        var parsed = CaptureAiResultParser.ParseMetadata(
            """{"values":{"invoiceNumber":"INV-42","totalAmount":125.50,"approved":true},"confidence":0.84,"evidence":["Invoice INV-42"]}""");

        Assert.Equal("\"INV-42\"", parsed.Values["invoiceNumber"]);
        Assert.Equal("125.50", parsed.Values["totalAmount"]);
        Assert.Equal("true", parsed.Values["approved"]);
        Assert.Equal(["Invoice INV-42"], parsed.Evidence);
        Assert.Throws<InvalidDataException>(() => CaptureAiResultParser.ParseMetadata(
            """{"values":[],"confidence":0.8}"""));
    }

    [Fact]
    public void Semantic_text_chunks_remain_page_scoped_and_bounded()
    {
        var pages = new[]
        {
            new DocumentFullTextPage(1, string.Join(' ', Enumerable.Repeat("invoice", 300))),
            new DocumentFullTextPage(2, "Payment is due in thirty days.")
        };

        var chunks = DocumentSemanticText.ChunkPages(pages, maximumCharacters: 500, overlapCharacters: 50);

        Assert.True(chunks.Count > 2);
        Assert.All(chunks, chunk => Assert.InRange(chunk.Text.Length, 1, 500));
        Assert.Equal(2, chunks[^1].PageNumber);
        Assert.Equal(1, chunks[^1].ChunkOrdinal);
    }

    [Fact]
    public void Grounded_answer_rejects_citations_outside_retrieved_pages()
    {
        var valid = DocumentSemanticAiProcessor.ValidateAnswer(
            """{"answer":"Payment is due in thirty days.","confidence":0.92,"citations":[{"page":2,"evidence":"due in thirty days"}]}""",
            new HashSet<int> { 2, 4 });

        Assert.Contains("thirty days", valid);
        Assert.Throws<InvalidDataException>(() => DocumentSemanticAiProcessor.ValidateAnswer(
            """{"answer":"Unsupported","confidence":0.8,"citations":[{"page":9,"evidence":"not retrieved"}]}""",
            new HashSet<int> { 2, 4 }));
    }

    [Fact]
    public void Capture_defaults_to_no_ai_without_changing_legacy_metadata_behavior()
    {
        var policy = CaptureSessionSettings.AiPolicy(null);

        Assert.Equal(CaptureMetadataPopulationMode.Automatic, CaptureSessionSettings.MetadataMode(null));
        Assert.Equal(CaptureAiProcessingMode.Manual, policy.Mode);
        Assert.False(policy.UsesAi);
        Assert.False(policy.ClassifyDocuments);
        Assert.False(policy.ExtractMetadata);
        Assert.False(policy.CreateSemanticIndex);
        Assert.Equal(20, policy.MaximumPagesPerRequest);
    }

    [Fact]
    public void Manual_ai_mode_ignores_capability_flags()
    {
        var settings = new Dictionary<string, string>
        {
            [CaptureSessionSettings.AiProcessingMode] = "Manual",
            [CaptureSessionSettings.AiClassifyDocuments] = "true",
            [CaptureSessionSettings.AiExtractMetadata] = "true"
        };

        var decision = CaptureSessionSettings.EvaluateAiWorkload(settings, 100);

        Assert.False(decision.Allowed);
        Assert.Equal("AiManualMode", decision.ReasonCode);
        Assert.False(CaptureSessionSettings.AiPolicy(settings).UsesAi);
    }

    [Fact]
    public void Ai_workload_enforces_page_limit_and_requires_background_job()
    {
        var settings = new Dictionary<string, string>
        {
            [CaptureSessionSettings.AiProcessingMode] = "OnDemand",
            [CaptureSessionSettings.AiExtractMetadata] = "true",
            [CaptureSessionSettings.AiPageSelectionMode] = "EntireDocument",
            [CaptureSessionSettings.AiMaximumPagesPerRequest] = "20"
        };

        var decision = CaptureSessionSettings.EvaluateAiWorkload(settings, 100);

        Assert.False(decision.Allowed);
        Assert.Equal("AiPageLimitExceeded", decision.ReasonCode);
        Assert.Equal(100, decision.RequestedPageCount);
        Assert.Equal(20, decision.MaximumPagesPerRequest);
        Assert.True(decision.RequiresBackgroundJob);
    }

    [Fact]
    public void On_demand_ai_allows_bounded_selected_pages()
    {
        var settings = new Dictionary<string, string>
        {
            [CaptureSessionSettings.AiProcessingMode] = "OnDemand",
            [CaptureSessionSettings.AiClassifyDocuments] = "true",
            [CaptureSessionSettings.AiPageSelectionMode] = "SelectedPages",
            [CaptureSessionSettings.AiMaximumPagesPerRequest] = "5"
        };

        var decision = CaptureSessionSettings.EvaluateAiWorkload(settings, 100, [1, 2, 2, 50]);

        Assert.True(decision.Allowed);
        Assert.Equal("AiWorkloadAllowed", decision.ReasonCode);
        Assert.Equal(3, decision.RequestedPageCount);
        Assert.False(decision.RequiresBackgroundJob);
    }

    [Fact]
    public void Automatic_ai_requires_server_authorization()
    {
        var settings = new Dictionary<string, string>
        {
            [CaptureSessionSettings.AiProcessingMode] = "Automatic",
            [CaptureSessionSettings.AiCreateSemanticIndex] = "true"
        };

        var denied = CaptureSessionSettings.EvaluateAiWorkload(settings, 3);
        var allowed = CaptureSessionSettings.EvaluateAiWorkload(settings, 3, automaticProcessingAllowed: true);

        Assert.False(denied.Allowed);
        Assert.Equal("AiAutomaticProcessingNotAllowed", denied.ReasonCode);
        Assert.True(allowed.Allowed);
    }

    [Theory]
    [InlineData("000001.tif")]
    [InlineData("PDF文档 2.pdf")]
    [InlineData("Résumé – final.png")]
    public void Capture_file_name_header_round_trips_utf8(string fileName)
    {
        var encoded = CaptureFileNameHeader.Encode(fileName);

        Assert.DoesNotContain('+', encoded);
        Assert.DoesNotContain('/', encoded);
        Assert.True(CaptureFileNameHeader.TryDecode(encoded, out var decoded));
        Assert.Equal(fileName, decoded);
    }

    [Fact]
    public void Agent_tokens_are_random_and_only_the_hash_needs_persistence()
    {
        var first = CaptureSecurity.CreateAgentToken();
        var second = CaptureSecurity.CreateAgentToken();

        Assert.Equal(64, first.Length);
        Assert.NotEqual(first, second);
        Assert.NotEqual(first, CaptureSecurity.HashAgentToken(first));
        Assert.True(CaptureSecurity.TokenMatches(first, CaptureSecurity.HashAgentToken(first)));
        Assert.False(CaptureSecurity.TokenMatches(second, CaptureSecurity.HashAgentToken(first)));
    }

    [Fact]
    public void Staging_object_keys_do_not_expose_the_tenant_identifier()
    {
        var key = CaptureObjectKey.Create("customer@example.test", Guid.Empty, Guid.Empty);

        Assert.DoesNotContain("customer", key, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith("tenants/", key, StringComparison.Ordinal);
        Assert.EndsWith(".cvobj", key, StringComparison.Ordinal);
    }

    [Fact]
    public void Resumable_chunk_keys_are_tenant_scoped_without_exposing_tenant_identifiers()
    {
        var sessionId = Guid.NewGuid();
        var uploadId = Guid.NewGuid();
        var key = CaptureObjectKey.CreateUploadChunk("customer@example.test", sessionId, uploadId, Guid.NewGuid());

        Assert.DoesNotContain("customer", key, StringComparison.OrdinalIgnoreCase);
        Assert.Contains($"/sessions/{sessionId:N}/uploads/{uploadId:N}/", key, StringComparison.Ordinal);
        Assert.EndsWith(".cvobj", key, StringComparison.Ordinal);
    }

    [Fact]
    public void Processing_checkpoint_keys_are_tenant_scoped_and_session_specific()
    {
        var sessionId = Guid.NewGuid();
        var first = CaptureObjectKey.CreateProcessingArtifact("customer@example.test", sessionId, Guid.NewGuid());
        var second = CaptureObjectKey.CreateProcessingArtifact("customer@example.test", sessionId, Guid.NewGuid());

        Assert.DoesNotContain("customer", first, StringComparison.OrdinalIgnoreCase);
        Assert.Contains($"/sessions/{sessionId:N}/processing/", first, StringComparison.Ordinal);
        Assert.Contains($"/sessions/{sessionId:N}/processing/", second, StringComparison.Ordinal);
        Assert.EndsWith(".cvobj", first, StringComparison.Ordinal);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public void Multi_file_capture_creates_one_content_item_for_each_original_only()
    {
        using var firstStream = new MemoryStream([1]);
        using var secondStream = new MemoryStream([2]);
        using var searchableStream = new MemoryStream([3]);
        var uploads = new DocumentArtifactUpload[]
        {
            new(firstStream, "000001.pdf", "application/pdf", DocumentArtifactType.Original, 1, 0),
            new(searchableStream, "searchable.pdf", "application/pdf", DocumentArtifactType.Preview, null, 0),
            new(secondStream, "000002.pdf", "application/pdf", DocumentArtifactType.Original, 2, 1)
        };
        var firstId = Guid.NewGuid();
        var derivedId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        var stored = new StoredObjectDescriptor(Guid.NewGuid(), "filesystem", "object", 1, 2,
            new string('a', 64), "AES-256-GCM", "key", 65536);
        var committed = new CommitDocumentArtifact[]
        {
            new(secondId, stored, DocumentArtifactType.Original, 2, 1, 1, "000002.pdf", "application/pdf", null),
            new(derivedId, stored, DocumentArtifactType.Preview, null, 0, 1, "searchable.pdf", "application/pdf", null),
            new(firstId, stored, DocumentArtifactType.Original, 1, 0, 1, "000001.pdf", "application/pdf", null)
        };

        Assert.True(DocumentContentItemPlanner.HasMultipleOriginals(uploads));
        var items = DocumentContentItemPlanner.CreateForOriginals(committed);

        Assert.Equal(2, items.Count);
        Assert.Equal([firstId, secondId], items.Select(item => item.ArtifactId));
        Assert.DoesNotContain(items, item => item.ArtifactId == derivedId);
    }

    [Fact]
    public void Form_submission_plans_one_ordered_compound_document_with_pdf_first()
    {
        var stored = new StoredObjectDescriptor(Guid.NewGuid(), "filesystem", "object", 1, 2,
            new string('a', 64), "AES-256-GCM", "key", 65536);
        var formPdfId = Guid.NewGuid();
        var firstSupportId = Guid.NewGuid();
        var secondSupportId = Guid.NewGuid();
        var committed = new CommitDocumentArtifact[]
        {
            new(secondSupportId, stored, DocumentArtifactType.Original, null, 2, 1,
                "Police Report.pdf", "application/pdf", null),
            new(formPdfId, stored, DocumentArtifactType.Original, null, 0, 1,
                "Completed Form.pdf", "application/pdf", null),
            new(firstSupportId, stored, DocumentArtifactType.Original, null, 1, 1,
                "Accident Photo.jpg", "image/jpeg", null)
        };

        var items = DocumentContentItemPlanner.CreateForOriginals(committed);

        Assert.Equal(3, items.Count);
        Assert.Equal([formPdfId, firstSupportId, secondSupportId],
            items.Select(item => item.ArtifactId));
    }

    [Theory]
    [InlineData(new[] { 1 }, new[] { 1 })]
    [InlineData(new[] { 1, 1 }, new[] { 1 })]
    [InlineData(new[] { 1, 2, 2 }, new[] { 1, 2 })]
    public void Capture_uploads_each_source_file_once_even_when_pdf_has_multiple_ocr_pages(
        int[] ocrPageOrdinals,
        int[] expectedSourceOrdinals)
    {
        var sourceOrdinals = CaptureSourceArtifactPlanner.SourceOrdinals(ocrPageOrdinals);

        Assert.Equal(expectedSourceOrdinals, sourceOrdinals);
    }

    [Theory]
    [InlineData(0.49)]
    [InlineData(1.01)]
    public void Profiles_reject_unsafe_automation_thresholds(decimal threshold)
    {
        var command = new SaveCaptureProfileCommand(null, "tenant", "Invoices", CaptureSourceKind.DesktopAgent,
            Guid.NewGuid(), null, Guid.NewGuid(), null, "Invoice {date}", null, null, null, threshold, true, null, "user");

        Assert.Throws<ArgumentException>(() => CaptureProfileValidator.Validate(command));
    }

    [Fact]
    public void Legacy_profiles_keep_automatic_metadata_and_viewer_search_defaults()
    {
        var settings = new Dictionary<string, string>();

        Assert.Equal(CaptureMetadataPopulationMode.Automatic, CaptureSessionSettings.MetadataMode(settings));
        Assert.Equal(CaptureContentSearchMode.ViewerOnly, CaptureSessionSettings.ContentSearch(settings));
        Assert.True(CaptureSessionSettings.UsesOcrMetadata(settings));
        Assert.True(CaptureSessionSettings.RequiresTextRecognition(settings));
        Assert.False(CaptureSessionSettings.RequiresMetadataConfirmation(settings));
    }

    [Fact]
    public void Manual_indexing_can_bypass_ocr_and_requires_confirmation()
    {
        var settings = new Dictionary<string, string>
        {
            [CaptureSessionSettings.MetadataPopulationMode] = CaptureMetadataPopulationMode.Manual.ToString(),
            [CaptureSessionSettings.ContentSearchMode] = CaptureContentSearchMode.Disabled.ToString()
        };

        Assert.False(CaptureSessionSettings.UsesOcrMetadata(settings));
        Assert.False(CaptureSessionSettings.RequiresTextRecognition(settings));
        Assert.True(CaptureSessionSettings.RequiresMetadataConfirmation(settings));
    }

    [Fact]
    public void Assisted_indexing_uses_ocr_but_still_requires_confirmation()
    {
        var settings = new Dictionary<string, string>
        {
            [CaptureSessionSettings.MetadataPopulationMode] = CaptureMetadataPopulationMode.Assisted.ToString(),
            [CaptureSessionSettings.ContentSearchMode] = CaptureContentSearchMode.Disabled.ToString()
        };

        Assert.True(CaptureSessionSettings.UsesOcrMetadata(settings));
        Assert.True(CaptureSessionSettings.RequiresTextRecognition(settings));
        Assert.True(CaptureSessionSettings.RequiresMetadataConfirmation(settings));
    }

    [Fact]
    public void External_metadata_only_runs_recognition_when_repository_search_is_enabled()
    {
        var settings = new Dictionary<string, string>
        {
            [CaptureSessionSettings.MetadataPopulationMode] = CaptureMetadataPopulationMode.External.ToString(),
            [CaptureSessionSettings.ContentSearchMode] = CaptureContentSearchMode.Repository.ToString()
        };

        Assert.False(CaptureSessionSettings.UsesOcrMetadata(settings));
        Assert.True(CaptureSessionSettings.RequiresTextRecognition(settings));
        Assert.False(CaptureSessionSettings.RequiresMetadataConfirmation(settings));
    }

    [Theory]
    [InlineData(CaptureSessionSettings.MetadataPopulationMode, "NotAMetadataMode")]
    [InlineData(CaptureSessionSettings.ContentSearchMode, "NotASearchMode")]
    public void Profiles_reject_unknown_indexing_policy_values(string setting, string value)
    {
        var settings = new Dictionary<string, string> { [setting] = value };
        var command = new SaveCaptureProfileCommand(null, "tenant", "Invalid policy",
            CaptureSourceKind.DesktopAgent, Guid.NewGuid(), null, Guid.NewGuid(), null,
            "Document {date}", null, null, settings, 0.95m, true, null, "user");

        Assert.Throws<ArgumentException>(() => CaptureProfileValidator.Validate(command));
    }

    [Fact]
    public void Profiles_reject_conflicting_fixed_and_barcode_boundaries()
    {
        var settings = new Dictionary<string, string>
        {
            [CaptureSessionSettings.FixedPagesPerDocument] = "3",
            [CaptureSessionSettings.BarcodeSeparators] = "true"
        };
        var command = new SaveCaptureProfileCommand(null, "tenant", "Three-page forms",
            CaptureSourceKind.DesktopAgent, Guid.NewGuid(), null, Guid.NewGuid(), null,
            "Form {candidate}", null, null, settings, 0.95m, true, null, "user");

        Assert.Throws<ArgumentException>(() => CaptureProfileValidator.Validate(command));
    }

    [Theory]
    [InlineData(CaptureSessionSettings.BarcodeSeparators, "true")]
    [InlineData(CaptureSessionSettings.FixedPagesPerDocument, "3")]
    public void Profiles_reject_blank_page_separators_with_another_automatic_boundary(
        string conflictingSetting, string conflictingValue)
    {
        var settings = new Dictionary<string, string>
        {
            [CaptureSessionSettings.BlankPageSeparators] = "true",
            [CaptureSessionSettings.BarcodeSeparators] = "false"
        };
        settings[conflictingSetting] = conflictingValue;
        var command = new SaveCaptureProfileCommand(null, "tenant", "Blank-sheet batches",
            CaptureSourceKind.DesktopAgent, Guid.NewGuid(), null, Guid.NewGuid(), null,
            "Form {candidate}", null, null, settings, 0.95m, true, null, "user");

        Assert.Throws<ArgumentException>(() => CaptureProfileValidator.Validate(command));
    }

    [Fact]
    public void Document_names_resolve_from_the_frozen_session_snapshot()
    {
        var session = Session(pageCount: 12);

        var name = CaptureDocumentNaming.Resolve("Batch {date} {pageCount} {sessionId}", session);

        Assert.Equal($"Batch 2026-08-03 12 {session.SessionId:N}", name);
        Assert.Equal($"Created automatically from capture session {session.SessionId:N}, candidate 1.",
            CaptureDocumentMarker.Create(session.SessionId));
        Assert.Equal("Batch 2026-08-03 3 002",
            CaptureDocumentNaming.Resolve("Batch {date} {pageCount} {candidate}", session, 3, 2));
    }

    [Fact]
    public void Destination_paths_resolve_index_fields_into_folder_segments()
    {
        var segments = CaptureDestinationPath.Resolve("Finance/Asd/{personName}/Reports",
            new Dictionary<string, string?> { ["personName"] = "\"person\"" });

        Assert.Equal(["Finance", "Asd", "person", "Reports"], segments);
    }

    [Fact]
    public void Capture_destination_wrapper_matches_provider_neutral_repository_policy()
    {
        var metadata = new Dictionary<string, string?>
        {
            ["indexField1"] = "\"ABC123\"",
            ["indexField2"] = "\"Chicago\""
        };
        const string pattern = "xyz/{indexField1}/qwerty/{indexField2}";

        var capture = CaptureDestinationPath.Resolve(pattern, metadata);
        var repository = RepositoryFilingPath.Resolve(pattern, metadata);

        Assert.Equal(["xyz", "ABC123", "qwerty", "Chicago"], repository);
        Assert.Equal(repository, capture);
    }

    [Theory]
    [InlineData("Finance/{missing}")]
    [InlineData("Finance/{personName}/../Reports")]
    public void Destination_paths_reject_missing_or_unsafe_segments(string pattern)
    {
        var metadata = new Dictionary<string, string?> { ["personName"] = "\"person\"" };

        Assert.Throws<ArgumentException>(() => CaptureDestinationPath.Resolve(pattern, metadata));
    }

    [Fact]
    public void Destination_paths_reject_folder_injection_from_index_values()
    {
        var metadata = new Dictionary<string, string?> { ["personName"] = "\"person/Reports\"" };

        Assert.Throws<ArgumentException>(() => CaptureDestinationPath.Resolve("Finance/{personName}", metadata));
    }

    [Fact]
    public void Ocr_confidence_uses_only_recognized_words()
    {
        const string tsv = "level\tpage_num\tblock_num\tpar_num\tline_num\tword_num\tleft\ttop\twidth\theight\tconf\ttext\n" +
                           "5\t1\t1\t1\t1\t1\t0\t0\t10\t10\t87.5\tInvoice\n" +
                           "5\t1\t1\t1\t1\t2\t0\t0\t10\t10\t-1\t\n";

        var values = CaptureAutomationPolicy.ParseTesseractWordConfidences(tsv);

        Assert.Equal([0.875m], values);
    }

    [Fact]
    public void Approved_exception_does_not_loop_back_to_review()
    {
        Assert.True(CaptureAutomationPolicy.RequiresReview(0.70m, 0.95m, reviewApproved: false));
        Assert.False(CaptureAutomationPolicy.RequiresReview(0.70m, 0.95m, reviewApproved: true));
    }

    [Fact]
    public void Separator_pages_create_candidates_and_are_not_document_pages()
    {
        var pages = new List<CaptureOcrPageResult>
        {
            new(1, "CV-SEPARATOR\nDocumentType=Invoice\nProfile=AccountsPayable", 0.99m),
            new(2, "Invoice first page", 0.98m), new(3, "Invoice second page", 0.96m),
            new(4, "Invoice third page", 0.97m),
            new(5, "CV-SEPARATOR\nDocumentType=Invoice", 0.99m),
            new(6, "Second invoice", 0.95m), new(7, "Page 2", 0.96m),
            new(8, "Page 3", 0.97m), new(9, "Page 4", 0.98m), new(10, "Page 5", 0.99m)
        };

        var candidates = CaptureBatchSplitter.Split(pages);

        Assert.Equal(2, candidates.Count);
        Assert.Equal([2, 3, 4], candidates[0].PageOrdinals);
        Assert.Equal([6, 7, 8, 9, 10], candidates[1].PageOrdinals);
        Assert.Equal(1, candidates[0].SeparatorPageOrdinal);
        Assert.Equal("Invoice", candidates[0].Directives.DocumentType);
        Assert.Equal("AccountsPayable", candidates[0].Directives.Profile);
    }

    [Fact]
    public void Fixed_page_batching_creates_deterministic_documents_and_keeps_partial_tail()
    {
        var pages = Enumerable.Range(1, 7)
            .Select(ordinal => new CaptureOcrPageResult(ordinal, $"Page {ordinal}", 0.95m)).ToArray();

        var candidates = CaptureBatchSplitter.SplitFixed(pages, 3);

        Assert.Equal(3, candidates.Count);
        Assert.Equal([1, 2, 3], candidates[0].PageOrdinals);
        Assert.Equal([4, 5, 6], candidates[1].PageOrdinals);
        Assert.Equal([7], candidates[2].PageOrdinals);
    }

    [Fact]
    public void Blank_pages_create_boundaries_and_are_excluded_from_documents()
    {
        var pages = new[]
        {
            new CaptureOcrPageResult(1, "First page", 0.95m),
            new CaptureOcrPageResult(2, "Second page", 0.97m),
            new CaptureOcrPageResult(4, "Third page", 0.96m),
            new CaptureOcrPageResult(7, "Fourth page", 0.98m)
        };

        var candidates = CaptureBatchSplitter.SplitOnBlankPages(pages, [3, 5, 6]);

        Assert.Equal(3, candidates.Count);
        Assert.Equal([1, 2], candidates[0].PageOrdinals);
        Assert.Null(candidates[0].SeparatorPageOrdinal);
        Assert.Equal([4], candidates[1].PageOrdinals);
        Assert.Equal(3, candidates[1].SeparatorPageOrdinal);
        Assert.Equal([7], candidates[2].PageOrdinals);
        Assert.Equal(6, candidates[2].SeparatorPageOrdinal);
    }

    [Fact]
    public void Folder_import_keeps_every_file_in_one_document()
    {
        var pages = new List<CaptureOcrPageResult>
        {
            new(1, "First page", 0.98m),
            new(2, "CV-SEPARATOR", 0.99m),
            new(3, "Last page", 0.97m)
        };

        var candidates = CaptureBatchSplitter.SingleDocument(pages);

        var candidate = Assert.Single(candidates);
        Assert.Equal([1, 2, 3], candidate.PageOrdinals);
        Assert.Null(candidate.SeparatorPageOrdinal);
    }

    [Fact]
    public void Folder_import_uses_the_source_folder_as_the_document_name()
    {
        var scannerSettings = new Dictionary<string, string>
        {
            [CaptureSessionSettings.GroupingMode] = CaptureSessionSettings.SingleDocumentGrouping,
            [CaptureSessionSettings.SourceFolderName] = "Customer-A"
        };
        var session = Session(pageCount: 2) with { ScannerSettings = scannerSettings };

        Assert.True(CaptureSessionSettings.UsesSingleDocumentGrouping(session));
        Assert.Equal("Customer-A", CaptureDocumentNaming.Resolve("{sourceFolderName}", session));
    }

    [Fact]
    public void Workstation_page_plan_applies_order_exclusions_and_rotation()
    {
        var first = Page(1);
        var second = Page(2);
        var third = Page(3);
        var plan = System.Text.Json.JsonSerializer.Serialize(new[]
        {
            new CapturePagePlanItem(third.PageId, 90),
            new CapturePagePlanItem(first.PageId, 0)
        });
        var session = Session(pageCount: 3) with
        {
            ScannerSettings = new Dictionary<string, string> { [CaptureSessionSettings.PagePlan] = plan }
        };

        var result = CapturePagePlanning.Apply(session, [first, second, third]);

        Assert.Equal([third.PageId, first.PageId], result.Select(item => item.Page.PageId));
        Assert.Equal([1, 2], result.Select(item => item.Page.Ordinal));
        Assert.Equal(90, result[0].RotationDegrees);
    }

    [Fact]
    public void Workstation_page_plan_rejects_unknown_pages()
    {
        var plan = System.Text.Json.JsonSerializer.Serialize(new[]
        {
            new CapturePagePlanItem(Guid.NewGuid(), 0)
        });
        var session = Session(pageCount: 1) with
        {
            ScannerSettings = new Dictionary<string, string> { [CaptureSessionSettings.PagePlan] = plan }
        };

        Assert.Throws<CaptureStateException>(() => CapturePagePlanning.Apply(session, [Page(1)]));
    }

    [Fact]
    public void Workstation_page_plan_preserves_contiguous_manual_document_boundaries()
    {
        var first = Page(1);
        var second = Page(2);
        var third = Page(3);
        var scannerSettings = new Dictionary<string, string>
        {
            [CaptureSessionSettings.PagePlan] = System.Text.Json.JsonSerializer.Serialize(new[]
            {
                new CapturePagePlanItem(first.PageId, 0, 1),
                new CapturePagePlanItem(second.PageId, 0, 2),
                new CapturePagePlanItem(third.PageId, 90, 2)
            })
        };

        var result = CapturePagePlanning.Apply(
            Session(pageCount: 3) with { ScannerSettings = scannerSettings }, [first, second, third]);

        Assert.Equal([1, 2, 2], result.Select(page => page.DocumentGroup));
        Assert.Equal(90, result[2].RotationDegrees);
    }

    [Fact]
    public void Workstation_page_plan_rejects_skipped_manual_document_groups()
    {
        var first = Page(1);
        var second = Page(2);
        var scannerSettings = new Dictionary<string, string>
        {
            [CaptureSessionSettings.PagePlan] = System.Text.Json.JsonSerializer.Serialize(new[]
            {
                new CapturePagePlanItem(first.PageId, 0, 1),
                new CapturePagePlanItem(second.PageId, 0, 3)
            })
        };

        Assert.Throws<CaptureStateException>(() => CapturePagePlanning.Apply(
            Session(pageCount: 2) with { ScannerSettings = scannerSettings }, [first, second]));
    }

    [Fact]
    public void Manual_document_boundaries_remain_authoritative_and_remove_separator_pages()
    {
        var pages = new[]
        {
            new CaptureOcrPageResult(1, "First document", 0.95m),
            new CaptureOcrPageResult(2, "CV-SEPARATOR\nDocumentType=Invoice", 0.99m),
            new CaptureOcrPageResult(3, "Second document page one", 0.91m),
            new CaptureOcrPageResult(4, "Second document page two", 0.93m)
        };

        var result = CaptureBatchSplitter.SplitByManualGroups(pages,
            new Dictionary<int, int> { [1] = 1, [2] = 2, [3] = 2, [4] = 2 });

        Assert.Equal(2, result.Count);
        Assert.Equal([1], result[0].PageOrdinals);
        Assert.Equal([3, 4], result[1].PageOrdinals);
        Assert.Equal(2, result[1].SeparatorPageOrdinal);
        Assert.Equal("Invoice", result[1].Directives.DocumentType);
    }

    [Fact]
    public void Tesseract_page_result_preserves_lines_for_separator_directives()
    {
        const string header = "level\tpage_num\tblock_num\tpar_num\tline_num\tword_num\tleft\ttop\twidth\theight\tconf\ttext\n";
        var tsv = header +
                  "5\t1\t1\t1\t1\t1\t0\t0\t10\t10\t99\tCV-SEPARATOR\n" +
                  "5\t1\t1\t1\t2\t1\t0\t0\t10\t10\t96\tDocumentType=Invoice\n";

        var result = CaptureAutomationPolicy.ParseTesseractPageResult(4, tsv);

        Assert.Equal("CV-SEPARATOR\nDocumentType=Invoice", result.Text);
        Assert.True(CaptureBatchSplitter.TryParseSeparator(result.Text, out var directives));
        Assert.Equal("Invoice", directives.DocumentType);
    }

    [Fact]
    public async Task Schema_guided_extraction_populates_only_configured_fields()
    {
        var extractor = new SchemaGuidedOcrFieldExtractionProcessor();
        var definition = InvoiceDocumentType();
        var pages = new[]
        {
            new CaptureOcrPageResult(1,
                "Vendor Name: ABC Supplies\nInvoice Number: INV-10458\nInvoice Date: 08/01/2026\nTotal Amount: $4,250.00\nIgnored: value",
                0.99m)
        };

        var result = await extractor.ExtractAsync(definition, pages,
            new Dictionary<string, string?>(), new Dictionary<string, string?>());

        Assert.False(result.HasValidationErrors);
        Assert.Equal("\"ABC Supplies\"", result.Metadata["vendorName"]);
        Assert.Equal("\"INV-10458\"", result.Metadata["invoiceNumber"]);
        Assert.Equal("\"2026-08-01\"", result.Metadata["invoiceDate"]);
        Assert.Equal("4250.00", result.Metadata["totalAmount"]);
        Assert.DoesNotContain("Ignored", result.Metadata.Keys);
    }

    [Fact]
    public async Task Missing_required_extracted_field_requires_review()
    {
        var extractor = new SchemaGuidedOcrFieldExtractionProcessor();

        var result = await extractor.ExtractAsync(InvoiceDocumentType(),
            [new CaptureOcrPageResult(1, "Vendor Name: ABC Supplies", 0.99m)],
            new Dictionary<string, string?>(), new Dictionary<string, string?>());

        Assert.True(result.HasValidationErrors);
        Assert.Contains("required", result.ValidationError, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Mixed_document_classifier_selects_the_schema_supported_by_ocr()
    {
        var invoice = InvoiceDocumentType();
        var report = CvReportDocumentType();

        var result = CaptureDocumentTypeClassifier.Classify([report, invoice],
            [new CaptureOcrPageResult(1,
                "Invoice Number: INV-10458\nVendor Name: ABC Supplies\nTotal Amount: 4250.00", 0.98m)],
            null, report.DocumentTypeId);

        Assert.Equal(invoice.DocumentTypeId, result.DocumentTypeId);
        Assert.True(result.Confidence >= 0.80m);
        Assert.Equal("OcrSchema", result.Source);
        Assert.Contains("Invoice", result.ResultJson, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Mixed_document_classifier_honors_an_eligible_separator_directive()
    {
        var invoice = InvoiceDocumentType();
        var report = CvReportDocumentType();

        var result = CaptureDocumentTypeClassifier.Classify([invoice, report],
            [new CaptureOcrPageResult(1, "Unstructured page", 0.95m)],
            report.TypeCode, invoice.DocumentTypeId);

        Assert.Equal(report.DocumentTypeId, result.DocumentTypeId);
        Assert.Equal(1m, result.Confidence);
        Assert.Equal("SeparatorDirective", result.Source);
    }

    [Fact]
    public void Mixed_document_classifier_routes_unrecognized_text_to_low_confidence_fallback()
    {
        var invoice = InvoiceDocumentType();
        var report = CvReportDocumentType();

        var result = CaptureDocumentTypeClassifier.Classify([invoice, report],
            [new CaptureOcrPageResult(1, "Generic scanned content", 0.95m)],
            null, report.DocumentTypeId);

        Assert.Equal(report.DocumentTypeId, result.DocumentTypeId);
        Assert.Equal(0m, result.Confidence);
        Assert.Equal("PrimaryFallback", result.Source);
    }

    [Fact]
    public void Folder_import_settings_resolve_grouping_and_path_metadata()
    {
        var settings = new Dictionary<string, string>
        {
            [CaptureSessionSettings.FolderGroupingMode] = "LeafFolder",
            [CaptureSessionSettings.FolderMetadataMappings] =
                "{\"department\":1,\"year\":2,\"vendor\":3}"
        };

        var metadata = CaptureFolderImportSettings.ResolveMetadata(settings,
            "Finance/2026/ABC Company/Invoices", ["department", "year", "vendor"]);

        Assert.Equal(CaptureFolderGroupingMode.LeafFolder,
            CaptureFolderImportSettings.GroupingMode(settings));
        Assert.Equal("\"Finance\"", metadata["department"]);
        Assert.Equal("\"2026\"", metadata["year"]);
        Assert.Equal("\"ABC Company\"", metadata["vendor"]);
    }

    [Fact]
    public void Folder_path_metadata_rejects_unknown_fields_and_missing_segments()
    {
        var unknownField = new Dictionary<string, string>
        {
            [CaptureSessionSettings.FolderMetadataMappings] = "{\"unknown\":1}"
        };
        var missingSegment = new Dictionary<string, string>
        {
            [CaptureSessionSettings.FolderMetadataMappings] = "{\"vendor\":3}"
        };

        Assert.Throws<ArgumentException>(() => CaptureFolderImportSettings.ResolveMetadata(
            unknownField, "Finance/2026", ["vendor"]));
        Assert.Throws<ArgumentException>(() => CaptureFolderImportSettings.ResolveMetadata(
            missingSegment, "Finance/2026", ["vendor"]));
    }

    [Fact]
    public void Watched_folder_settings_and_enrollment_uri_are_validated()
    {
        var settings = CaptureWatchedFolderSettings.From(new Dictionary<string, string>
        {
            [CaptureSessionSettings.WatchInputPath] = @"C:\Scans\Incoming",
            [CaptureSessionSettings.WatchStabilitySeconds] = "45",
            [CaptureSessionSettings.WatchRetryCount] = "4"
        });
        var watchId = Guid.NewGuid();
        var parsed = WatchLaunchUri.Parse($"contentverse-capture://watch/{watchId:N}?token=secret-token");

        Assert.Equal(45, settings.StabilitySeconds);
        Assert.Equal(4, settings.RetryCount);
        Assert.Equal("_processed", settings.ProcessedFolder);
        Assert.Equal(watchId, parsed.WatchId);
        Assert.Equal("secret-token", parsed.Token);
        Assert.Throws<ArgumentException>(() => CaptureWatchedFolderSettings.From(new Dictionary<string, string>
        {
            [CaptureSessionSettings.WatchProcessedFolder] = "same",
            [CaptureSessionSettings.WatchErrorFolder] = "same"
        }));
    }

    [Fact]
    public void Watched_folder_discovery_groups_naturally_and_waits_for_stability()
    {
        var root = Path.Combine(Path.GetTempPath(), $"capture-watch-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(root, "Case-10"));
        Directory.CreateDirectory(Path.Combine(root, "Case-2"));
        Directory.CreateDirectory(Path.Combine(root, "_processed"));
        try
        {
            File.WriteAllText(Path.Combine(root, "Case-10", "002.jpg"), "page");
            File.WriteAllText(Path.Combine(root, "Case-10", "001.jpg"), "page");
            File.WriteAllText(Path.Combine(root, "Case-2", "001.pdf"), "page");
            File.WriteAllText(Path.Combine(root, "_processed", "ignored.pdf"), "page");
            var batches = WatchedFolderDiscovery.Discover(root, CaptureFolderGroupingMode.FirstLevelFolder,
                "_processed", "_error");
            var tracker = new WatchedFolderStabilityTracker();
            var started = DateTimeOffset.UtcNow;

            Assert.Equal(["Case-2", "Case-10"], batches.Select(item => item.Name));
            Assert.EndsWith("001.jpg", batches[1].Files[0], StringComparison.OrdinalIgnoreCase);
            Assert.Empty(tracker.Observe(batches, started, TimeSpan.FromSeconds(30)));
            Assert.Equal(2, tracker.Observe(batches, started.AddSeconds(31), TimeSpan.FromSeconds(30)).Count);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void Sidecar_metadata_parses_flat_json_xml_and_quoted_csv()
    {
        var json = CaptureSidecarMetadata.Parse("metadata.json",
            """{"invoiceNumber":"INV-42","totalAmount":125.50,"approved":true}""");
        var xml = CaptureSidecarMetadata.Parse("metadata.xml",
            """<metadata><vendorName>Acme &amp; Co</vendorName></metadata>""");
        var csv = CaptureSidecarMetadata.Parse("metadata.csv",
            "invoiceNumber,vendorName\r\nINV-43,\"Acme, Inc.\"\r\n");

        Assert.Equal("\"INV-42\"", json["invoiceNumber"]);
        Assert.Equal("125.50", json["totalAmount"]);
        Assert.Equal("Acme & Co", System.Text.Json.JsonSerializer.Deserialize<string>(xml["vendorName"]!));
        Assert.Equal("\"Acme, Inc.\"", csv["vendorName"]);
    }

    [Fact]
    public void Sidecar_metadata_rejects_nested_or_duplicate_values()
    {
        Assert.Throws<InvalidDataException>(() =>
            CaptureSidecarMetadata.Parse("metadata.json", """{"invoice":{"number":"42"}}"""));
        Assert.Throws<InvalidDataException>(() => CaptureSidecarMetadata.Merge([
            CaptureSidecarMetadata.Parse("metadata.json", """{"invoiceNumber":"42"}"""),
            CaptureSidecarMetadata.Parse("index.xml", """<metadata><invoiceNumber>43</invoiceNumber></metadata>""")
        ]));
    }

    [Fact]
    public async Task Watched_folder_discovery_includes_sidecar_in_stability_signature()
    {
        var root = Path.Combine(Path.GetTempPath(), $"capture-sidecar-watch-{Guid.NewGuid():N}");
        var batchFolder = Path.Combine(root, "Invoice-42");
        Directory.CreateDirectory(batchFolder);
        try
        {
            File.WriteAllText(Path.Combine(batchFolder, "001.pdf"), "page");
            var metadataPath = Path.Combine(batchFolder, "metadata.json");
            File.WriteAllText(metadataPath, """{"invoiceNumber":"42"}""");
            var first = Assert.Single(WatchedFolderDiscovery.Discover(root,
                CaptureFolderGroupingMode.FirstLevelFolder, "_processed", "_error"));

            Assert.Equal(metadataPath, Assert.Single(first.SidecarFiles));
            await Task.Delay(20);
            File.WriteAllText(metadataPath, """{"invoiceNumber":"43"}""");
            var changed = Assert.Single(WatchedFolderDiscovery.Discover(root,
                CaptureFolderGroupingMode.FirstLevelFolder, "_processed", "_error"));
            Assert.NotEqual(first.Signature, changed.Signature);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task Watched_folder_source_fingerprint_is_content_based_and_path_scoped()
    {
        var root = Path.Combine(Path.GetTempPath(), $"capture-source-fingerprint-{Guid.NewGuid():N}");
        var source = Path.Combine(root, "Report-100");
        Directory.CreateDirectory(source);
        try
        {
            var page = Path.Combine(source, "001.pdf");
            var sidecar = Path.Combine(source, "metadata.json");
            await File.WriteAllTextAsync(page, "page-one");
            await File.WriteAllTextAsync(sidecar, "{\"reportNumber\":\"100\"}");
            var batch = new WatchedFolderBatch(source, "Report-100", "Finance/Report-100", source,
                [page], [sidecar], false, "stability-signature");

            var first = await WatchedFolderSourceFingerprint.ComputeAsync(batch);
            File.SetLastWriteTimeUtc(page, DateTime.UtcNow.AddMinutes(-10));
            var unchanged = await WatchedFolderSourceFingerprint.ComputeAsync(batch);
            var moved = await WatchedFolderSourceFingerprint.ComputeAsync(
                batch with { RelativePath = "Archive/Report-100" });
            await File.WriteAllTextAsync(page, "page-two");
            var changed = await WatchedFolderSourceFingerprint.ComputeAsync(batch);

            Assert.Equal(64, first.Length);
            Assert.Equal(first, unchanged);
            Assert.NotEqual(first, moved);
            Assert.NotEqual(first, changed);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void Uploaded_folder_source_fingerprint_uses_committed_manifest_and_review_plan()
    {
        var session = Session(2) with
        {
            ScannerSettings = new Dictionary<string, string>
            {
                [CaptureSessionSettings.GroupingMode] = CaptureSessionSettings.SingleDocumentGrouping,
                [CaptureSessionSettings.SourceFolderName] = "Report-100",
                [CaptureSessionSettings.SourceRelativePath] = "Finance/Report-100"
            },
            DefaultMetadata = new Dictionary<string, string?> { ["reportNumber"] = "\"100\"" }
        };
        var first = Page(1) with { PlaintextSha256 = new string('a', 64), PlaintextSizeBytes = 100 };
        var second = Page(2) with { PlaintextSha256 = new string('b', 64), PlaintextSizeBytes = 200 };
        var plan = new[] { new PlannedCapturePage(first, 0, 1), new PlannedCapturePage(second, 90, 1) };

        var fingerprint = CaptureSourceFingerprint.FromCommittedPages(session, plan);
        var same = CaptureSourceFingerprint.FromCommittedPages(session, plan);
        var reordered = CaptureSourceFingerprint.FromCommittedPages(session, plan.Reverse().ToArray());
        var regrouped = CaptureSourceFingerprint.FromCommittedPages(session,
            [plan[0], plan[1] with { DocumentGroup = 2 }]);

        Assert.Equal(64, fingerprint.Length);
        Assert.Equal(fingerprint, same);
        Assert.NotEqual(fingerprint, reordered);
        Assert.NotEqual(fingerprint, regrouped);
    }

    [Fact]
    public void Pdf_rasterized_pages_use_strict_contiguous_numeric_names()
    {
        Assert.Equal(1, PopplerCapturePdfRasterizer.PageNumber(
            Path.Combine("work", "capture-1.png"), "capture"));
        Assert.Equal(42, PopplerCapturePdfRasterizer.PageNumber(
            Path.Combine("work", "capture-42.png"), "capture"));
        Assert.Throws<InvalidDataException>(() => PopplerCapturePdfRasterizer.PageNumber(
            Path.Combine("work", "capture-final.png"), "capture"));
        Assert.Throws<InvalidDataException>(() => PopplerCapturePdfRasterizer.PageNumber(
            Path.Combine("work", "other-1.png"), "capture"));
    }

    [Fact]
    public async Task Staging_cleanup_deletes_claimed_objects_then_marks_and_audits_completion()
    {
        var claimId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();
        var page = Page(1) with { SessionId = sessionId, ObjectKey = "capture/object-1", StorageId = "filesystem" };
        var processingArtifact = new CaptureProcessingArtifact(
            Guid.NewGuid(), "tenant", sessionId, 1, "SearchablePdf", 1,
            "candidate-1.pdf", "application/pdf", "filesystem", "capture/checkpoint-1",
            "wrapped-key", 200, 240, "sha256", DateTimeOffset.UtcNow);
        var repository = new CleanupRepositoryStub(new CaptureStagingCleanupSweep(
            [new ExpiredCaptureSession(Guid.NewGuid(), "tenant", "user", 0, 0)],
            [new CaptureStagingCleanupClaim(claimId, sessionId, "tenant", "user",
                CaptureSessionStatus.Completed, 1, [page], null, [processingArtifact])]));
        var store = new ObjectStoreStub();
        var audit = new AuditTrailStub();
        var processor = new CaptureStagingCleanupProcessor(repository, store, audit,
            NullLogger<CaptureStagingCleanupProcessor>.Instance);

        await processor.SweepAsync(new CaptureStagingCleanupOptions());

        Assert.Equal(["capture/object-1", "capture/checkpoint-1"], store.DeletedKeys);
        Assert.Equal(("tenant", sessionId, claimId), repository.Completed);
        Assert.Null(repository.Failed);
        Assert.Contains(audit.Events, item => item.Action == AuditAction.CaptureSessionExpired);
        Assert.Contains(audit.Events, item => item.Action == AuditAction.CaptureStagingCleaned &&
            item.Metadata["objectCount"] == "2");
    }

    [Fact]
    public void Image_processing_settings_are_profile_driven_and_validated()
    {
        var settings = CaptureImageProcessingSettings.From(new Dictionary<string, string>
        {
            [CaptureSessionSettings.AutoCrop] = "true",
            [CaptureSessionSettings.RemoveBlankPages] = "false",
            [CaptureSessionSettings.BlankPageInkThresholdPercent] = "1.25"
        });

        Assert.True(settings.AutoDeskew);
        Assert.True(settings.AutoCrop);
        Assert.False(settings.RemoveBlankPages);
        Assert.Equal(1.25m, settings.BlankPageInkThresholdPercent);
        Assert.True(settings.BarcodeSeparators);
        Assert.Throws<ArgumentException>(() => CaptureImageProcessingSettings.From(new Dictionary<string, string>
        {
            [CaptureSessionSettings.BlankPageInkThresholdPercent] = "8"
        }));
    }

    [Fact]
    public void Blank_page_detection_is_conservative_and_keeps_content_pages()
    {
        var root = Path.Combine(Path.GetTempPath(), $"capture-image-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var blankPath = Path.Combine(root, "blank.png");
            var contentPath = Path.Combine(root, "content.png");
            WritePortableGraymap(blankPath, includeContent: false);
            WritePortableGraymap(contentPath, includeContent: true);

            Assert.True(CaptureImageEnhancement.IsBlank(blankPath, 0.5m));
            Assert.False(CaptureImageEnhancement.IsBlank(contentPath, 0.5m));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }

        static void WritePortableGraymap(string path, bool includeContent)
        {
            const int width = 256;
            const int height = 256;
            var header = System.Text.Encoding.ASCII.GetBytes($"P5\n{width} {height}\n255\n");
            var pixels = Enumerable.Repeat((byte)255, width * height).ToArray();
            if (includeContent)
                for (var y = 50; y < 100; y++)
                    for (var x = 25; x < 230; x++) pixels[y * width + x] = 0;
            File.WriteAllBytes(path, [.. header, .. pixels]);
        }
    }

    [Fact]
    public void Governed_qr_separator_is_detected_before_ocr()
    {
        var path = Path.Combine(Path.GetTempPath(), $"capture-separator-{Guid.NewGuid():N}.ppm");
        try
        {
            var writer = new BarcodeWriterPixelData
            {
                Format = BarcodeFormat.QR_CODE,
                Options = new QrCodeEncodingOptions { Width = 800, Height = 800, Margin = 4 }
            };
            var code = writer.Write("CV-SEPARATOR\nDocumentType=Invoice");
            var header = System.Text.Encoding.ASCII.GetBytes($"P6\n{code.Width} {code.Height}\n255\n");
            var rgb = new byte[code.Width * code.Height * 3];
            for (int source = 0, target = 0; source < code.Pixels.Length; source += 4)
            {
                rgb[target++] = code.Pixels[source + 2];
                rgb[target++] = code.Pixels[source + 1];
                rgb[target++] = code.Pixels[source];
            }
            File.WriteAllBytes(path, [.. header, .. rgb]);
            var settings = new CaptureImageProcessingSettings(false, false, false, false,
                false, 0.5m, true);

            var result = CaptureImageEnhancement.Prepare(path, "image/png", 0, settings);

            Assert.Contains(CaptureBatchSplitter.SeparatorToken, result.SeparatorBarcode,
                StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private static CaptureSession Session(int pageCount) => new(
        Guid.Parse("be348faf-d8ed-487c-aa4c-afdc1fcfe783"), "tenant", Guid.NewGuid(),
        CaptureSourceKind.DesktopAgent, Guid.NewGuid(), null, Guid.NewGuid(), 7, null, null,
        "Batch {date}", null, new Dictionary<string, string?>(), new Dictionary<string, string>(),
        0.95m, "user", CaptureSessionStatus.Open,
        pageCount, pageCount, 1024, null, null, null, null, null, false,
        DateTimeOffset.Parse("2026-08-03T10:00:00Z"),
        DateTimeOffset.Parse("2026-08-03T09:00:00Z"), DateTimeOffset.Parse("2026-08-03T09:30:00Z"), null);

    private static CapturePage Page(int ordinal) => new(
        Guid.NewGuid(), Guid.NewGuid(), "tenant", ordinal, $"page-{ordinal}.jpg", "image/jpeg",
        "filesystem", $"object-{ordinal}", "key", 100, 128, new string('a', 64), DateTimeOffset.UtcNow);

    private static DocumentTypeDefinition InvoiceDocumentType()
    {
        var fields = new[]
        {
            Field("vendorName", "Vendor Name", DocumentMetadataFieldType.Text),
            Field("invoiceNumber", "Invoice Number", DocumentMetadataFieldType.Text),
            Field("invoiceDate", "Invoice Date", DocumentMetadataFieldType.Date),
            Field("totalAmount", "Total Amount", DocumentMetadataFieldType.Currency)
        };
        return new DocumentTypeDefinition(Guid.NewGuid(), "tenant", "Invoice", DocumentTypeLifecycleStatus.Active,
            1, "Invoice", null, null, DocumentTypeRoomScope.AllRooms, null, true, null, null, [], fields,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
    }

    private static DocumentTypeDefinition CvReportDocumentType()
    {
        var fields = new[]
        {
            Field("reportNumber", "Report Number", DocumentMetadataFieldType.Text),
            Field("candidateName", "Candidate Name", DocumentMetadataFieldType.Text),
            Field("skills", "Skills", DocumentMetadataFieldType.MultilineText)
        };
        return new DocumentTypeDefinition(Guid.NewGuid(), "tenant", "CVReport", DocumentTypeLifecycleStatus.Active,
            2, "CV Report", "Candidate skills and experience report", null,
            DocumentTypeRoomScope.AllRooms, null, true, null, null, [], fields,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
    }

    private static DocumentMetadataFieldDefinition Field(
        string key, string label, DocumentMetadataFieldType type) =>
        new(Guid.NewGuid(), key, label, type, 1, true, true, false,
            DocumentFieldUniquenessScope.None, null, [], null, false);

    private sealed class CleanupRepositoryStub(CaptureStagingCleanupSweep sweep) : ICaptureStagingCleanupRepository
    {
        public (string TenantId, Guid SessionId, Guid ClaimId)? Completed { get; private set; }
        public (string TenantId, Guid SessionId, Guid ClaimId, string Error)? Failed { get; private set; }
        public ValueTask<CaptureStagingCleanupSweep> ClaimStagingCleanupAsync(
            DateTimeOffset at, TimeSpan completedRetention, TimeSpan failedRetention,
            TimeSpan leaseDuration, int limit, CancellationToken cancellationToken = default) => ValueTask.FromResult(sweep);
        public ValueTask<bool> CompleteStagingCleanupAsync(
            string tenantId, Guid sessionId, Guid claimId, DateTimeOffset completedAt,
            CancellationToken cancellationToken = default)
        {
            Completed = (tenantId, sessionId, claimId);
            return ValueTask.FromResult(true);
        }
        public ValueTask<bool> FailStagingCleanupAsync(
            string tenantId, Guid sessionId, Guid claimId, string error,
            CancellationToken cancellationToken = default)
        {
            Failed = (tenantId, sessionId, claimId, error);
            return ValueTask.FromResult(true);
        }
    }

    private sealed class ObjectStoreStub : IEncryptedObjectStore
    {
        public string StorageId => "filesystem";
        public string ProviderType => "Test";
        public string DisplayName => "Test";
        public List<string> DeletedKeys { get; } = [];
        public ValueTask<StoredObjectDescriptor> PutAsync(
            string tenantId, string objectKey, Stream plaintext, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public ValueTask CopyToAsync(
            string tenantId, ArtifactStorageLocator artifact, Stream destination,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask DeleteAsync(
            string tenantId, string objectKey, CancellationToken cancellationToken = default)
        {
            DeletedKeys.Add(objectKey);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class AuditTrailStub : IAuditTrail
    {
        public List<AuditEvent> Events { get; } = [];
        public ValueTask AppendAsync(AuditEvent auditEvent, CancellationToken cancellationToken = default)
        {
            Events.Add(auditEvent);
            return ValueTask.CompletedTask;
        }
    }
}
