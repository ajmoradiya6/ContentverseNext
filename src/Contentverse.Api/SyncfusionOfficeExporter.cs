using System.Text.Json;
using Contentverse.Modules.Viewer;
using Syncfusion.EJ2.Spreadsheet;
using WordDocument = Syncfusion.EJ2.DocumentEditor.WordDocument;
using WordFormat = Syncfusion.DocIO.FormatType;

namespace Contentverse.Api;

internal sealed record OfficeExportRequest(JsonElement Content);
internal sealed record OfficeExportResult(byte[] Bytes, string MediaType);

internal static class SyncfusionOfficeExporter
{
    internal static OfficeExportResult Export(string fileName, JsonElement content)
    {
        if (!OfficeEditingFormats.Supports(fileName))
            throw new NotSupportedException("This format does not support same-format editing. Download it to edit externally.");
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        if (extension is ".xls" or ".xlsx" or ".csv")
        {
            // saveAsJson returns an envelope; Workbook.Save expects the workbook itself.
            var model = content.TryGetProperty("jsonObject", out var json) ? json : content;
            if (model.TryGetProperty("Workbook", out var workbook)) model = workbook;
            if (model.ValueKind != JsonValueKind.Object || !model.TryGetProperty("sheets", out _))
                throw new ArgumentException("A spreadsheet workbook is required.");
            using var stream = Workbook.Save<Stream>(new SaveSettings
            {
                JSONData = model.GetRawText(),
                PdfLayoutSettings = "{\"FitSheetOnOnePage\":false}",
                FileName = Path.GetFileNameWithoutExtension(fileName),
                SaveType = extension switch { ".xls" => SaveType.Xls, ".csv" => SaveType.Csv, _ => SaveType.Xlsx }
            });
            using var output = new MemoryStream();
            if (stream.CanSeek) stream.Position = 0;
            stream.CopyTo(output);
            return new(output.ToArray(), extension switch
            {
                ".xls" => "application/vnd.ms-excel",
                ".csv" => "text/csv",
                _ => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"
            });
        }

        var sfdt = content.ValueKind == JsonValueKind.String ? content.GetString()! : content.GetRawText();
        using var document = WordDocument.Save(sfdt);
        using var result = new MemoryStream();
        document.Save(result, extension switch
        {
            ".doc" => WordFormat.Doc,
            ".dot" => WordFormat.Dot,
            ".dotx" => WordFormat.Dotx,
            ".rtf" => WordFormat.Rtf,
            _ => WordFormat.Docx
        });
        return new(result.ToArray(), extension switch
        {
            ".doc" or ".dot" => "application/msword",
            ".dotx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.template",
            ".rtf" => "application/rtf",
            _ => "application/vnd.openxmlformats-officedocument.wordprocessingml.document"
        });
    }
}
