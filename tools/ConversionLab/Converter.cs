using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Syncfusion.DocIO;
using Syncfusion.DocIO.DLS;
using Syncfusion.DocIORenderer;
using Syncfusion.Drawing;
using Syncfusion.Pdf;
using Syncfusion.Pdf.Graphics;
using Syncfusion.Pdf.Parsing;
using Syncfusion.XlsIO;
using Syncfusion.XlsIORenderer;

namespace ConversionLab;
internal record Converted(byte[] Pdf, int Pages, string[] Notes);
internal static class Converter
{
    internal static Converted Convert(byte[] bytes, string name, bool compact)
    {
        var ext = Path.GetExtension(name).ToLowerInvariant();
        var notes = new List<string>();
        byte[] output;
        using var source = new MemoryStream(bytes);
        if (ext == ".pdf") { output = bytes; notes.Add("PDF baseline: original bytes retained in standard mode."); }
        else if (ext is ".tif" or ".tiff" or ".jpg" or ".jpeg" or ".png" or ".bmp")
        {
            using var pdf = new PdfDocument();
            pdf.Compression = PdfCompressionLevel.Best;
            using var tiff = ext is ".tif" or ".tiff" ? new PdfTiffImage(source) : null;
            using var bitmap = tiff is null ? new PdfBitmap(source) : null;
            PdfImage image = (PdfImage?)tiff ?? bitmap!;
            var frames = tiff?.FrameCount ?? 1;
            if (frames > 200) throw new InvalidDataException("This lab is limited to 200 image pages per file.");
            for (var i = 0; i < frames; i++)
            {
                if (image is PdfTiffImage frameImage) frameImage.ActiveFrame = i;
                if ((long)image.Width * image.Height > 100_000_000) throw new InvalidDataException("An image page exceeds the lab's 100 megapixel limit.");
                var section = pdf.Sections.Add();
                section.PageSettings.Margins.All = 0;
                // Fit to A4, preserving aspect ratio and all source pixels. No raster downsampling.
                var landscape = image.Width > image.Height;
                section.PageSettings.Size = landscape ? new SizeF(842, 595) : new SizeF(595, 842);
                var page = section.Pages.Add();
                var size = page.GetClientSize();
                var scale = Math.Min(size.Width / image.Width, size.Height / image.Height);
                var w = image.Width * scale; var h = image.Height * scale;
                page.Graphics.DrawImage(image, new RectangleF((size.Width-w)/2, (size.Height-h)/2, w, h));
            }
            output = Save(pdf);
            notes.Add("All image frames included; fitted to A4 without cropping or raster downsampling. Original physical page dimensions are not retained.");
            notes.Add("Image-only PDF: no OCR, searchable text, or word-based highlighting is added.");
        }
        else if (ext is ".doc" or ".docx" or ".docm" or ".dot" or ".dotx" or ".dotm" or ".rtf")
        {
            using var word = new WordDocument(source, ext switch {
                ".doc" => FormatType.Doc, ".dot" => FormatType.Dot, ".docm" => FormatType.Docm,
                ".dotm" => FormatType.Dotm, ".dotx" => FormatType.Dotx, ".rtf" => FormatType.Rtf, _ => FormatType.Docx });
            using var renderer = new DocIORenderer();
            using var pdf = renderer.ConvertToPDF(word);
            output = Save(pdf);
            notes.Add("Word print representation. Macros are not executed or embedded. Check fonts, pagination, and layout against the original.");
        }
        else if (ext is ".xls" or ".xlsx" or ".xlsm" or ".xlsb" or ".csv")
        {
            using var engine = new ExcelEngine();
            var workbook = engine.Excel.Workbooks.Open(source);
            try
            {
                var renderer = new XlsIORenderer();
                using var pdf = renderer.ConvertToPDF(workbook);
                output = Save(pdf);
            }
            finally { workbook.Close(); }
            notes.Add("Workbook print representation using print settings; verify sheet coverage and page breaks. Formulas/macros are not editable in the PDF.");
        }
        else if (ext is ".msg" or ".eml")
        {
            var text = ReadEmail(source, ext);
            using var word = new WordDocument();
            var section = word.AddSection();
            foreach (var line in text.Replace("\r", "").Split('\n'))
                section.AddParagraph().AppendText(line);
            using var renderer = new DocIORenderer();
            using var pdf = renderer.ConvertToPDF(word);
            output = Save(pdf);
            notes.Add("EMAIL TEXT BASELINE ONLY: headers and text body; HTML styling and inline images are not reproduced. Attachments are not converted or embedded.");
            notes.Add("This result must not be used to estimate full-fidelity HTML email conversion size or performance.");
        }
        else throw new NotSupportedException("Supported: PDF, TIFF, JPEG, PNG, BMP, Word, Excel/CSV, MSG and EML. DjVu is not included.");
        using var loaded = new PdfLoadedDocument(output);
        if (compact)
        {
            loaded.Compress(new PdfCompressionOptions { CompressImages = true, ImageQuality = 60 });
            using var compressed = new MemoryStream();
            loaded.Save(compressed);
            output = compressed.ToArray();
            notes.Add("Compact mode requests image recompression at quality 60. It can reduce image quality and is not guaranteed to make every file smaller.");
        }
        return new(output, loaded.Pages.Count, notes.ToArray());
    }
    internal static byte[] Save(PdfDocument pdf) { using var result = new MemoryStream(); pdf.Save(result); return result.ToArray(); }
    private static string ReadEmail(Stream source, string ext)
    {
        if (ext == ".msg")
        {
            using var msg = new MsgReader.Outlook.Storage.Message(source, FileAccess.Read, true);
            return $"Subject: {msg.Subject}\nFrom: {msg.Sender?.DisplayName} <{msg.Sender?.Email}>\nRecipients: {string.Join(", ", msg.Recipients.Select(r => r.Email))}\nDate: {msg.SentOn}\nAttachments (not rendered): {msg.Attachments.Count}\n\n{msg.BodyText ?? PlainHtml(msg.BodyHtml ?? "")}";
        }
        var eml = MsgReader.Mime.Message.Load(source);
        var part = eml.TextBody ?? eml.HtmlBody;
        var body = part?.Body is { } data ? (part.BodyEncoding ?? Encoding.UTF8).GetString(data) : "";
        if (eml.TextBody is null) body = PlainHtml(body);
        return $"Subject: {eml.Headers.Subject}\nFrom: {eml.Headers.From}\nTo: {string.Join(", ", eml.Headers.To)}\nDate: {eml.Headers.DateSent}\n\n{body}";
    }
    private static string PlainHtml(string value) => WebUtility.HtmlDecode(Regex.Replace(
        Regex.Replace(value, @"<(script|style)\b[^>]*>.*?</\1>", "", RegexOptions.IgnoreCase | RegexOptions.Singleline, TimeSpan.FromSeconds(2)),
        "<[^>]+>", " ", RegexOptions.None, TimeSpan.FromSeconds(2)));
}
