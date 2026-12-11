using System.Text.Json;
using Contentverse.Modules.Forms;
using Syncfusion.Pdf;
using Syncfusion.Pdf.Graphics;
using Syncfusion.Pdf.Parsing;
using Xunit;

namespace Contentverse.Api.Tests;

public sealed class SyncfusionFormPdfProcessorTests
{
    [Fact]
    public async Task Inspect_and_render_completed_pdf_preserve_template_and_flatten_output()
    {
        using var template = CreateTemplate();
        var processor = new SyncfusionFormPdfProcessor();
        var inspection = processor.Inspect(template);
        Assert.Equal(1, inspection.PageCount);
        Assert.Empty(inspection.SourceFields);

        using var definition = JsonDocument.Parse("""
            {"schemaVersion":"1.0","title":"Claim","pages":[{"pageKey":"claim","title":"Claim","elements":[
              {"elementKey":"claimant","kind":"shortText","label":"Claimant"}
            ]}],"rules":[],"pdfLayout":{"status":"Ready","template":{"fileName":"claim.pdf","sha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","pageCount":1,"sourceFieldCount":0},"placements":[
              {"placementKey":"pdf_claimant","elementKey":"claimant","pageNumber":1,"bounds":{"x":0.2,"y":0.35,"width":0.45,"height":0.05}}
            ]}}
            """);
        using var values = JsonDocument.Parse("""{"claimant":"Avery Johnson"}""");
        template.Position = 0;
        await using var output = new MemoryStream();
        await processor.RenderCompletedAsync(template, definition.RootElement, values.RootElement,
            new("SUB-1001", DateTimeOffset.Parse("2026-08-18T12:00:00Z"), "1",
                "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", ["evidence.pdf"]), output);
        Assert.True(output.Length > template.Length);
        if (Environment.GetEnvironmentVariable("CONTENTVERSE_FORM_PDF_QA_OUTPUT") is { Length: > 0 } qaOutput)
            await File.WriteAllBytesAsync(qaOutput, output.ToArray());
        output.Position = 0;
        using var completed = new PdfLoadedDocument(output);
        Assert.Equal(1, completed.Pages.Count);
        Assert.True(completed.Form is null || completed.Form.Fields.Count == 0);
    }

    [Fact]
    public async Task Render_completed_web_form_creates_pdf_without_uploaded_template()
    {
        using var definition = JsonDocument.Parse("""
            {"schemaVersion":"1.0","title":"Customer request","pages":[{"pageKey":"request","title":"Request details","description":"Tell us what you need and attach supporting evidence.","elements":[
              {"elementKey":"intro","kind":"heading","label":"Customer information"},
              {"elementKey":"customer","kind":"shortText","label":"Customer","required":true},
              {"elementKey":"initials","kind":"initials","label":"Initials","required":true},
              {"elementKey":"approval","kind":"signature","label":"Signature","required":true},
              {"elementKey":"evidence","kind":"fileUpload","label":"Evidence"}
            ]}],"rules":[],"pdfLayout":null}
            """);
        using var values = JsonDocument.Parse("""{"customer":"Ada Corp","initials":{"mode":"typed","value":"AL"},"approval":{"mode":"drawn","strokes":[[{"x":0.1,"y":0.7},{"x":0.35,"y":0.2},{"x":0.6,"y":0.75},{"x":0.9,"y":0.3}]],"signedAt":"2026-08-18T12:00:00Z"}}""");
        var processor = new SyncfusionFormPdfProcessor();
        await using var output = new MemoryStream();

        await processor.RenderCompletedWebFormAsync(definition.RootElement, values.RootElement,
            new("FRM-2026-1", DateTimeOffset.Parse("2026-08-18T12:00:00Z"), "1",
                new string('a', 64), ["evidence.pdf"],
                new("Ada Insurance", "#5b4ee8", "#ffffff", "Questions? Contact customer support.", null,
                    Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAusB9Y9ZlP8AAAAASUVORK5CYII="),
                    "image/png"),
                new Dictionary<string, IReadOnlyList<string>> { ["evidence"] = ["evidence.pdf"] },
                "Submit this secure request to Ada Insurance."), output);

        Assert.True(output.Length > 0);
        if (Environment.GetEnvironmentVariable("CONTENTVERSE_FORM_PDF_QA_OUTPUT") is { Length: > 0 } qaOutput)
            await File.WriteAllBytesAsync(qaOutput, output.ToArray());
        output.Position = 0;
        using var completed = new PdfLoadedDocument(output);
        Assert.True(completed.Pages.Count >= 1);
    }

    private static MemoryStream CreateTemplate()
    {
        var output = new MemoryStream();
        using var document = new PdfDocument();
        var page = document.Pages.Add();
        var title = new PdfStandardFont(PdfFontFamily.Helvetica, 18, PdfFontStyle.Bold);
        page.Graphics.DrawString("Property Claim", title, PdfBrushes.Black, 72, 72);
        document.Save(output);
        output.Position = 0;
        return output;
    }
}
