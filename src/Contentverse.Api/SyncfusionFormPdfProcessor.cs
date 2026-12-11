using System.Text.Json;
using Contentverse.Modules.Forms;
using Syncfusion.Pdf;
using Syncfusion.Pdf.Graphics;
using Syncfusion.Pdf.Interactive;
using Syncfusion.Pdf.Parsing;

namespace Contentverse.Api;

internal sealed class SyncfusionFormPdfProcessor : IFormPdfProcessor
{
    public FormPdfInspection Inspect(Stream pdf)
    {
        using var document = new PdfLoadedDocument(pdf);
        if (document.Pages.Count is < 1 or > 500)
            throw new FormValidationException("PdfPageCountInvalid", "PDF templates must contain between 1 and 500 pages.");
        var fields = new List<FormPdfSourceField>();
        if (document.Form is not null)
        foreach (PdfLoadedField field in document.Form.Fields)
        {
            if (field.Page is null || field is not PdfLoadedStyledField styled) continue;
            var pageNumber = PageNumber(document, field.Page);
            if (pageNumber < 1) continue;
            var page = (PdfLoadedPage)document.Pages[pageNumber - 1];
            var bounds = styled.Bounds;
            fields.Add(new(field.Name, SourceKind(field), pageNumber,
                Ratio(bounds.X, page.Size.Width), Ratio(bounds.Y, page.Size.Height),
                Ratio(bounds.Width, page.Size.Width), Ratio(bounds.Height, page.Size.Height)));
        }
        return new(document.Pages.Count, fields);
    }

    public ValueTask RenderCompletedAsync(Stream template, JsonElement definition, JsonElement responses,
        FormPdfRenderContext context, Stream destination, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        FormSchemaRegistry.EnsureValid(definition);
        if (responses.ValueKind != JsonValueKind.Object)
            throw new FormValidationException("ResponsesObjectRequired", "PDF responses must be a JSON object.");
        using var document = new PdfLoadedDocument(template);
        var layout = definition.GetProperty("pdfLayout");
        var placements = layout.GetProperty("placements");
        foreach (var placement in placements.EnumerateArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var key = placement.GetProperty("elementKey").GetString()!;
            if (!responses.TryGetProperty(key, out var value)) continue;
            var pageNumber = placement.GetProperty("pageNumber").GetInt32();
            if (pageNumber < 1 || pageNumber > document.Pages.Count) continue;
            var text = DisplayValue(value);
            var sourceName = placement.TryGetProperty("sourceFieldName", out var source) && source.ValueKind == JsonValueKind.String
                ? source.GetString() : null;
            if (!IsSignatureValue(value) && !string.IsNullOrWhiteSpace(sourceName) && TryFill(document, sourceName!, value, text)) continue;
            var page = (PdfLoadedPage)document.Pages[pageNumber - 1];
            var bounds = Rectangle(placement.GetProperty("bounds"), page);
            DrawValue(page, bounds, value, text);
        }
        if (document.Form is not null) document.Form.FlattenFields();
        DrawEvidence(document, context);
        document.Save(destination);
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.CompletedTask;
    }

    public ValueTask RenderCompletedWebFormAsync(JsonElement definition, JsonElement responses,
        FormPdfRenderContext context, Stream destination, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        FormSchemaRegistry.EnsureValid(definition);
        if (responses.ValueKind != JsonValueKind.Object)
            throw new FormValidationException("ResponsesObjectRequired", "PDF responses must be a JSON object.");
        using var document = new PdfDocument();
        var titleFont = new PdfStandardFont(PdfFontFamily.Helvetica, 18, PdfFontStyle.Bold);
        var pageTitleFont = new PdfStandardFont(PdfFontFamily.Helvetica, 13, PdfFontStyle.Bold);
        var headingFont = new PdfStandardFont(PdfFontFamily.Helvetica, 11, PdfFontStyle.Bold);
        var labelFont = new PdfStandardFont(PdfFontFamily.Helvetica, 9, PdfFontStyle.Bold);
        var valueFont = new PdfStandardFont(PdfFontFamily.Helvetica, 9);
        var mutedFont = new PdfStandardFont(PdfFontFamily.Helvetica, 7.5f);
        var primary = ParsePdfColor(context.Brand?.PrimaryColor ?? "#5b4ee8", new PdfColor(91, 78, 232));
        var borderPen = new PdfPen(new PdfColor(216, 220, 232));
        var fieldBrush = new PdfSolidBrush(new PdfColor(249, 250, 253));
        var mutedBrush = new PdfSolidBrush(new PdfColor(105, 112, 133));
        var logicalPages = definition.TryGetProperty("pages", out var pages) && pages.ValueKind == JsonValueKind.Array
            ? pages.EnumerateArray().ToArray() : [];
        for (var pageIndex = 0; pageIndex < logicalPages.Length; pageIndex++)
        {
            var formPage = logicalPages[pageIndex];
            PdfPage page = document.Pages.Add();
            var y = DrawWebHeader(page, definition, context, primary, titleFont, valueFont, mutedFont, mutedBrush);
            y = DrawLogicalPageHeading(page, formPage, pageIndex, logicalPages.Length, y, pageTitleFont, mutedFont, primary, mutedBrush, false);
            foreach (var element in Elements(formPage))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var kind = ReadString(element, "kind");
                var key = ReadString(element, "elementKey");
                var label = ReadString(element, "label") ?? key ?? string.Empty;
                var requiredHeight = ElementHeight(kind, element, context, key);
                if (y + requiredHeight > page.Size.Height - 38)
                {
                    page = document.Pages.Add();
                    y = DrawWebHeader(page, definition, context, primary, titleFont, valueFont, mutedFont, mutedBrush);
                    y = DrawLogicalPageHeading(page, formPage, pageIndex, logicalPages.Length, y, pageTitleFont, mutedFont, primary, mutedBrush, true);
                }
                if (kind is "pageBreak" or "spacer") continue;
                if (kind is "heading" or "section")
                {
                    page.Graphics.DrawString(TrimPdfText(label, 160), headingFont,
                        new PdfSolidBrush(primary), 28, y + 4); y += 25; continue;
                }
                if (kind is "instructions" or "paragraph")
                {
                    var text = ReadString(element, "content") ?? label;
                    page.Graphics.DrawString(TrimPdfText(text, 180), valueFont, mutedBrush, 28, y);
                    y += requiredHeight; continue;
                }
                if (string.IsNullOrWhiteSpace(key)) continue;
                page.Graphics.DrawString(TrimPdfText(label, 120), labelFont, PdfBrushes.Black, 28, y);
                y += 13;
                if (kind == "fileUpload")
                {
                    var files = context.SupportingFilesByField?.TryGetValue(key, out var matches) == true ? matches : [];
                    var height = Math.Max(28, 14 + files.Count * 12);
                    DrawFieldBackground(page.Graphics, borderPen, fieldBrush, 28, y, page.Size.Width - 56, height);
                    if (files.Count == 0) page.Graphics.DrawString("No file attached", valueFont, mutedBrush, 36, y + 9);
                    else for (var index = 0; index < files.Count; index++)
                        page.Graphics.DrawString("- " + TrimPdfText(Path.GetFileName(files[index]), 150), valueFont,
                            PdfBrushes.Black, 36, y + 8 + index * 12);
                    y += height + 12; continue;
                }
                if (kind is "signature" or "initials")
                {
                    var height = kind == "initials" ? 44f : 70f;
                    DrawFieldBackground(page.Graphics, borderPen, PdfBrushes.White, 28, y, page.Size.Width - 56, height);
                    if (responses.TryGetProperty(key, out var captured) && IsSignatureValue(captured))
                        DrawSignature(page.Graphics, new PlacementBounds(28, y, page.Size.Width - 56, height), captured);
                    else page.Graphics.DrawString("Not provided", valueFont, mutedBrush, 36, y + 10);
                    y += height + 12; continue;
                }
                if (kind is "consent" or "yesNo")
                {
                    var answer = responses.TryGetProperty(key, out var consent) && IsTrue(consent);
                    DrawFieldBackground(page.Graphics, borderPen, fieldBrush, 28, y, page.Size.Width - 56, 28);
                    page.Graphics.DrawRectangle(borderPen, 36, y + 7, 12, 12);
                    if (answer) page.Graphics.DrawString("X", labelFont, new PdfSolidBrush(primary), 38, y + 7);
                    page.Graphics.DrawString(answer ? "I agree" : "No", valueFont, PdfBrushes.Black, 56, y + 8);
                    y += 40; continue;
                }
                var fieldHeight = kind == "longText" ? 44f : 28f;
                DrawFieldBackground(page.Graphics, borderPen, fieldBrush, 28, y, page.Size.Width - 56, fieldHeight);
                var value = responses.TryGetProperty(key, out var answerValue) ? DisplayWebValue(kind, answerValue) : "Not provided";
                page.Graphics.DrawString(TrimPdfText(value, kind == "longText" ? 180 : 120), valueFont,
                    PdfBrushes.Black, 36, y + 8);
                y += fieldHeight + 12;
            }
        }
        for (var index = 0; index < document.Pages.Count; index++)
            DrawWebFooter(document.Pages[index], context, index + 1, document.Pages.Count, mutedFont, mutedBrush);
        document.Save(destination);
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.CompletedTask;
    }

    private static float DrawWebHeader(PdfPage page, JsonElement definition, FormPdfRenderContext context,
        PdfColor primary, PdfFont titleFont, PdfFont valueFont, PdfFont mutedFont, PdfBrush mutedBrush)
    {
        page.Graphics.DrawRectangle(new PdfSolidBrush(primary), 0, 0, page.Size.Width, 7);
        var left = 28f;
        if (context.Brand?.LogoBytes is { Length: > 0 } logoBytes)
        {
            try
            {
                using var logoStream = new MemoryStream(logoBytes, writable: false);
                var logo = new PdfBitmap(logoStream);
                page.Graphics.DrawImage(logo, 28, 20, 34, 34);
                left = 72;
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException) { }
        }
        var organization = context.Brand?.OrganizationName ?? "Contentverse";
        page.Graphics.DrawString(TrimPdfText(organization, 100), valueFont, PdfBrushes.Black, left, 25);
        page.Graphics.DrawString("Secure document intake", mutedFont, mutedBrush, left, 39);
        page.Graphics.DrawString(TrimPdfText(ReadString(definition, "title") ?? "Completed form", 120),
            titleFont, PdfBrushes.Black, 28, 70);
        var description = context.FormDescription ?? ReadString(definition, "description");
        if (!string.IsNullOrWhiteSpace(description))
        {
            page.Graphics.DrawString(TrimPdfText(description, 180), valueFont, mutedBrush, 28, 94);
            return 126;
        }
        return 105;
    }

    private static float DrawLogicalPageHeading(PdfPage page, JsonElement formPage, int pageIndex, int pageCount,
        float y, PdfFont pageTitleFont, PdfFont mutedFont, PdfColor primary, PdfBrush mutedBrush, bool continued)
    {
        page.Graphics.DrawString($"Step {pageIndex + 1} of {pageCount}", mutedFont, mutedBrush, 28, y);
        y += 17;
        var title = ReadString(formPage, "title") ?? $"Page {pageIndex + 1}";
        if (continued) title += " (continued)";
        page.Graphics.DrawString(TrimPdfText(title, 120), pageTitleFont, new PdfSolidBrush(primary), 28, y);
        y += 21;
        var description = ReadString(formPage, "description");
        if (!string.IsNullOrWhiteSpace(description))
        {
            page.Graphics.DrawString(TrimPdfText(description, 180), mutedFont, mutedBrush, 28, y);
            y += 28;
        }
        return y + 4;
    }

    private static float ElementHeight(string? kind, JsonElement element, FormPdfRenderContext context, string? key)
    {
        if (kind is "pageBreak" or "spacer") return 0;
        if (kind is "heading" or "section") return 25;
        if (kind is "instructions" or "paragraph") return 38;
        if (kind == "fileUpload")
        {
            var count = key is not null && context.SupportingFilesByField?.TryGetValue(key, out var files) == true ? files.Count : 0;
            return 25 + Math.Max(28, 14 + count * 12) + 12;
        }
        if (kind == "signature") return 95;
        if (kind == "initials") return 69;
        if (kind is "consent" or "yesNo") return 53;
        return kind == "longText" ? 69 : 53;
    }

    private static void DrawFieldBackground(PdfGraphics graphics, PdfPen border, PdfBrush fill,
        float x, float y, float width, float height)
    {
        graphics.DrawRectangle(fill, x, y, width, height);
        graphics.DrawRectangle(border, x, y, width, height);
    }

    private static void DrawWebFooter(PdfPageBase page, FormPdfRenderContext context, int pageNumber,
        int pageCount, PdfFont font, PdfBrush brush)
    {
        var evidence = $"{context.SubmissionReference} | {context.SubmittedAt:yyyy-MM-dd HH:mm:ss 'UTC'} | Form {context.FormVersion} | Page {pageNumber} of {pageCount}";
        page.Graphics.DrawString(TrimPdfText(evidence, 220), font, brush, 28, page.Size.Height - 22);
        if (!string.IsNullOrWhiteSpace(context.Brand?.SupportText))
            page.Graphics.DrawString(TrimPdfText(context.Brand.SupportText!, 100), font, brush,
                page.Size.Width - 200, page.Size.Height - 22);
    }

    private static PdfColor ParsePdfColor(string value, PdfColor fallback)
    {
        if (value.Length != 7 || value[0] != '#' || !value[1..].All(Uri.IsHexDigit)) return fallback;
        return new PdfColor(Convert.ToByte(value[1..3], 16), Convert.ToByte(value[3..5], 16), Convert.ToByte(value[5..7], 16));
    }

    private static bool TryFill(PdfLoadedDocument document, string name, JsonElement value, string text)
    {
        var field = document.Form?.Fields[name];
        switch (field)
        {
            case PdfLoadedTextBoxField textBox: textBox.Text = text; return true;
            case PdfLoadedCheckBoxField checkBox: checkBox.Checked = IsTrue(value); return true;
            case PdfLoadedRadioButtonListField radio: radio.SelectedValue = text; return true;
            case PdfLoadedComboBoxField combo: combo.SelectedValue = text; return true;
            case PdfLoadedListBoxField list: list.SelectedValue = [text]; return true;
            default: return false;
        }
    }

    private static void DrawValue(PdfLoadedPage page, PlacementBounds bounds, JsonElement value, string text)
    {
        page.Graphics.DrawRectangle(PdfBrushes.White, bounds.X, bounds.Y, bounds.Width, bounds.Height);
        if (IsSignatureValue(value))
        {
            DrawSignature(page.Graphics, bounds, value);
            return;
        }
        if (value.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            var square = Math.Min(bounds.Width, bounds.Height);
            page.Graphics.DrawRectangle(PdfPens.Black, bounds.X, bounds.Y, square, square);
            if (IsTrue(value))
            {
                var markFont = new PdfStandardFont(PdfFontFamily.Helvetica, Math.Max(8, square * .72f), PdfFontStyle.Bold);
                page.Graphics.DrawString("X", markFont, PdfBrushes.Black, bounds.X, bounds.Y);
            }
            return;
        }
        var font = new PdfStandardFont(PdfFontFamily.Helvetica, Math.Clamp(bounds.Height * .58f, 7, 12));
        page.Graphics.DrawString(text, font, PdfBrushes.Black, bounds.X, bounds.Y);
    }

    private static bool IsSignatureValue(JsonElement value) => value.ValueKind == JsonValueKind.Object
        && value.TryGetProperty("mode", out var mode)
        && mode.ValueKind == JsonValueKind.String
        && mode.GetString() is "typed" or "drawn";

    private static void DrawSignature(PdfGraphics graphics, PlacementBounds bounds, JsonElement value)
    {
        var padding = Math.Min(bounds.Width, bounds.Height) * .08f;
        var x = bounds.X + padding;
        var y = bounds.Y + padding;
        var width = Math.Max(1, bounds.Width - padding * 2);
        var height = Math.Max(1, bounds.Height - padding * 2);
        var mode = ReadString(value, "mode");
        if (mode == "typed")
        {
            var typed = ReadString(value, "value") ?? ReadString(value, "typedName") ?? string.Empty;
            var font = new PdfStandardFont(PdfFontFamily.Helvetica, Math.Clamp(height * .58f, 8, 18), PdfFontStyle.Italic);
            graphics.DrawString(TrimPdfText(typed, 120), font, PdfBrushes.Black, x, y);
            return;
        }
        if (!value.TryGetProperty("strokes", out var strokes) || strokes.ValueKind != JsonValueKind.Array) return;
        foreach (var stroke in strokes.EnumerateArray())
        {
            if (stroke.ValueKind != JsonValueKind.Array || stroke.GetArrayLength() < 2) continue;
            JsonElement? previous = null;
            foreach (var point in stroke.EnumerateArray())
            {
                if (previous is { } from)
                    graphics.DrawLine(PdfPens.Black,
                        x + (float)from.GetProperty("x").GetDouble() * width,
                        y + (float)from.GetProperty("y").GetDouble() * height,
                        x + (float)point.GetProperty("x").GetDouble() * width,
                        y + (float)point.GetProperty("y").GetDouble() * height);
                previous = point;
            }
        }
    }

    private static void DrawEvidence(PdfLoadedDocument document, FormPdfRenderContext context)
    {
        if (document.Pages.Count == 0) return;
        var page = (PdfLoadedPage)document.Pages[document.Pages.Count - 1];
        var files = context.SupportingFileNames.Count == 0 ? "No supporting files" :
            string.Join(", ", context.SupportingFileNames.Select(Path.GetFileName));
        var evidence = $"Contentverse {context.SubmissionReference} | {context.SubmittedAt:yyyy-MM-dd HH:mm:ss 'UTC'} | Form {context.FormVersion} | {context.DefinitionHash[..Math.Min(12, context.DefinitionHash.Length)]} | {files}";
        if (evidence.Length > 240) evidence = evidence[..237] + "...";
        var bounds = new PlacementBounds(12, Math.Max(0, page.Size.Height - 13), Math.Max(10, page.Size.Width - 24), 9);
        page.Graphics.DrawRectangle(PdfBrushes.White, bounds.X, bounds.Y, bounds.Width, bounds.Height);
        var font = new PdfStandardFont(PdfFontFamily.Helvetica, 5.5f);
        page.Graphics.DrawString(evidence, font, PdfBrushes.Gray, bounds.X, bounds.Y);
    }

    private static PlacementBounds Rectangle(JsonElement bounds, PdfLoadedPage page) => new(
        (float)(bounds.GetProperty("x").GetDouble() * page.Size.Width),
        (float)(bounds.GetProperty("y").GetDouble() * page.Size.Height),
        (float)(bounds.GetProperty("width").GetDouble() * page.Size.Width),
        (float)(bounds.GetProperty("height").GetDouble() * page.Size.Height));

    private static decimal Ratio(float value, float total) => total <= 0 ? 0 : Math.Round((decimal)(value / total), 6);
    private static int PageNumber(PdfLoadedDocument document, PdfPageBase page)
    {
        for (var index = 0; index < document.Pages.Count; index++)
            if (ReferenceEquals(document.Pages[index], page)) return index + 1;
        return 0;
    }
    private static bool IsTrue(JsonElement value) => value.ValueKind == JsonValueKind.True || value.ValueKind == JsonValueKind.String && bool.TryParse(value.GetString(), out var result) && result;
    private static string DisplayValue(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString() ?? string.Empty,
        JsonValueKind.True => "Yes",
        JsonValueKind.False => "No",
        JsonValueKind.Array => string.Join(", ", value.EnumerateArray().Select(DisplayValue)),
        JsonValueKind.Null or JsonValueKind.Undefined => string.Empty,
        _ => value.GetRawText()
    };
    private static IEnumerable<JsonElement> Elements(JsonElement page) =>
        page.TryGetProperty("elements", out var elements) && elements.ValueKind == JsonValueKind.Array
            ? elements.EnumerateArray() : [];
    private static string? ReadString(JsonElement value, string property) =>
        value.TryGetProperty(property, out var item) && item.ValueKind == JsonValueKind.String ? item.GetString() : null;
    private static string DisplayWebValue(string? kind, JsonElement value)
    {
        if (kind is "signature" or "initials" && value.ValueKind == JsonValueKind.Object)
        {
            var mode = ReadString(value, "mode");
            if (mode == "typed") return ReadString(value, "value") ?? ReadString(value, "typedName") ?? string.Empty;
            return "Drawn electronic signature captured";
        }
        return DisplayValue(value);
    }
    private static string TrimPdfText(string value, int maximum) => value.Length <= maximum ? value : value[..(maximum - 3)] + "...";
    private static string SourceKind(PdfLoadedField field) => field switch
    {
        PdfLoadedTextBoxField => "Text",
        PdfLoadedCheckBoxField => "Checkbox",
        PdfLoadedRadioButtonListField => "Radio",
        PdfLoadedComboBoxField => "Dropdown",
        PdfLoadedListBoxField => "List",
        PdfLoadedSignatureField => "Signature",
        _ => field.GetType().Name.Replace("PdfLoaded", string.Empty).Replace("Field", string.Empty)
    };
    private readonly record struct PlacementBounds(float X, float Y, float Width, float Height);
}
