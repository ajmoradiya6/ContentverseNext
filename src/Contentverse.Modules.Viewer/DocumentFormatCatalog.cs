namespace Contentverse.Modules.Viewer;

public sealed class DocumentFormatCatalog : IDocumentFormatCatalog
{
    private static readonly DocumentFormatActions DownloadOnlyActions = Actions();

    private static readonly DocumentFormatDefinition Unknown = new(
        "unknown",
        "Other file",
        DocumentFormatHandler.DownloadOnly,
        new HashSet<string>(StringComparer.OrdinalIgnoreCase),
        new HashSet<string>(StringComparer.OrdinalIgnoreCase),
        DownloadOnlyActions,
        false);

    private static readonly IReadOnlyCollection<DocumentFormatDefinition> Definitions =
    [
        Define(
            "pdf", "PDF document", DocumentFormatHandler.SyncfusionPdf,
            [".pdf"], ["application/pdf"],
            Actions(preview: true, annotate: true, split: true, merge: true, print: true, export: true,
                sign: true, index: true, thumbnail: true)),
        Define(
            "word", "Word processing document", DocumentFormatHandler.SyncfusionDocument,
            [".doc", ".docx", ".docm", ".dot", ".dotm", ".dotx", ".rtf"],
            ["application/msword", "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                "application/rtf"],
            Actions(preview: true, edit: true, print: true, export: true,
                index: true, thumbnail: true), true),
        Define(
            "spreadsheet", "Spreadsheet", DocumentFormatHandler.SyncfusionSpreadsheet,
            [".xls", ".xlsx", ".xlsm", ".xlsb", ".csv"],
            ["application/vnd.ms-excel", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                "text/csv"],
            Actions(preview: true, edit: true, print: true, export: true, index: true, thumbnail: true), true),
        Define(
            "open-document", "OpenDocument file", DocumentFormatHandler.DownloadOnly,
            [".odt", ".ods"],
            ["application/vnd.oasis.opendocument.text", "application/vnd.oasis.opendocument.spreadsheet"],
            DownloadOnlyActions),
        Define(
            "presentation", "Presentation", DocumentFormatHandler.DownloadOnly,
            [".ppt", ".pptx", ".pps", ".ppsx", ".pptm", ".potm", ".potx", ".ppam", ".ppsm", ".odp"],
            ["application/vnd.ms-powerpoint", "application/vnd.openxmlformats-officedocument.presentationml.presentation",
                "application/vnd.oasis.opendocument.presentation"],
            DownloadOnlyActions),
        Define(
            "image", "Image", DocumentFormatHandler.BrowserImage,
            [".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".ico", ".svg"],
            ["image/jpeg", "image/png", "image/gif", "image/bmp", "image/webp", "image/x-icon", "image/vnd.microsoft.icon", "image/svg+xml"],
            Actions(preview: true, edit: true, print: true, export: true, index: true, thumbnail: true)),
        Define(
            "scanned-image", "Scanned image", DocumentFormatHandler.ImagePipeline,
            [".tif", ".tiff", ".ccit"],
            ["image/tiff", "image/ccitt"],
            Actions(preview: true, edit: true, print: true, export: true,
                index: true, thumbnail: true), true),
        Define(
            "text", "Text document", DocumentFormatHandler.BrowserText,
            [".txt", ".log", ".xml", ".xsl"],
            ["text/plain", "application/xml", "text/xml"],
            Actions(preview: true, print: true, export: true, index: true, thumbnail: true)),
        Define(
            "html", "HTML document", DocumentFormatHandler.BrowserText,
            [".html", ".htm"], ["text/html"],
            Actions(preview: true, print: true, export: true, index: true, thumbnail: true)),
        Define(
            "email-message", "Email message", DocumentFormatHandler.EmailMessage,
            [".msg", ".eml"], ["application/vnd.ms-outlook", "message/rfc822"],
            Actions(edit: true, preview: true, print: true, export: true, index: true, thumbnail: true), true),
        Define(
            "djvu", "DjVu document", DocumentFormatHandler.DjVu,
            [".djvu", ".djv"], ["image/vnd.djvu", "image/x-djvu"],
            Actions(preview: true, print: true, export: true, index: true, thumbnail: true), true),
        Define(
            "video", "Video", DocumentFormatHandler.BrowserVideo,
            [".mp4", ".mov", ".webm", ".mkv", ".avi", ".m4v"],
            ["video/mp4", "video/quicktime", "video/webm", "video/x-matroska", "video/x-msvideo"],
            Actions(preview: true, thumbnail: true)),
        Define(
            "cad", "CAD drawing", DocumentFormatHandler.DownloadOnly,
            [".dwg", ".dwf", ".dxf", ".sldprt", ".sldasm", ".slddrw"],
            ["image/vnd.dwg", "model/vnd.dwf"],
            DownloadOnlyActions),
        Define(
            "archive", "ZIP archive", DocumentFormatHandler.BrowserArchive,
            [".zip"], ["application/zip", "application/x-zip-compressed"],
            Actions(preview: true, export: true, thumbnail: true))
    ];

    public DocumentFormatDefinition Resolve(string fileNameOrExtension, string? mediaType)
    {
        var extension = NormalizeExtension(fileNameOrExtension);
        var normalizedMediaType = NormalizeMediaType(mediaType);

        return Definitions.FirstOrDefault(definition =>
                   extension.Length > 0 && definition.Extensions.Contains(extension))
               ?? Definitions.FirstOrDefault(definition =>
                   normalizedMediaType.Length > 0 && definition.MediaTypes.Contains(normalizedMediaType))
               ?? Unknown;
    }

    public IReadOnlyCollection<DocumentFormatDefinition> List() => Definitions;

    internal static string NormalizeExtension(string fileNameOrExtension)
    {
        if (string.IsNullOrWhiteSpace(fileNameOrExtension)) return string.Empty;
        var extension = fileNameOrExtension.StartsWith('.')
            ? fileNameOrExtension
            : Path.GetExtension(fileNameOrExtension);
        return extension.Trim().ToLowerInvariant();
    }

    internal static string NormalizeMediaType(string? mediaType) =>
        string.IsNullOrWhiteSpace(mediaType)
            ? "application/octet-stream"
            : mediaType.Split(';', 2)[0].Trim().ToLowerInvariant();

    private static DocumentFormatDefinition Define(
        string code,
        string name,
        DocumentFormatHandler handler,
        string[] extensions,
        string[] mediaTypes,
        DocumentFormatActions actions,
        bool requiresServerPreparation = false) =>
        new(
            code,
            name,
            handler,
            new HashSet<string>(extensions, StringComparer.OrdinalIgnoreCase),
            new HashSet<string>(mediaTypes, StringComparer.OrdinalIgnoreCase),
            actions,
            requiresServerPreparation);

    private static DocumentFormatActions Actions(
        bool preview = false,
        bool edit = false,
        bool annotate = false,
        bool redact = false,
        bool split = false,
        bool merge = false,
        bool print = false,
        bool export = false,
        bool compare = false,
        bool sign = false,
        bool index = false,
        bool thumbnail = false) =>
        new(true, preview, edit, annotate, redact, split, merge, print, export, compare, sign, index,
            thumbnail, true, true);
}
