namespace Contentverse.Contracts.Jobs;

public enum DocumentJobType
{
    NormalizeDocument,
    GenerateThumbnail,
    RenderPreview,
    RenderPdf,
    SplitPdf,
    MergePdf,
    ConvertOfficeDocument,
    ExtractText,
    RunOcr,
    BatchScanImport,
    CaptureAiInference,
    BuildDocumentSemanticIndex,
    DocumentQuestionAnswer,
    IndexDocument
}
