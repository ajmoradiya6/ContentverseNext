using System.Text.Json;
using Newtonsoft.Json;
using Syncfusion.DocIO;
using Syncfusion.XlsIO;
using Xunit;
using EditorDocument = Syncfusion.EJ2.DocumentEditor.WordDocument;
using EditorFormat = Syncfusion.EJ2.DocumentEditor.FormatType;
using WordDocument = Syncfusion.DocIO.DLS.WordDocument;

namespace Contentverse.Api.Tests;

public sealed class SyncfusionOfficeExporterTests
{
    [Theory]
    [InlineData(".doc", FormatType.Doc)]
    [InlineData(".docx", FormatType.Docx)]
    [InlineData(".dot", FormatType.Dot)]
    [InlineData(".dotx", FormatType.Dotx)]
    [InlineData(".rtf", FormatType.Rtf)]
    public void Word_export_reopens_in_original_format_with_edited_text(string extension, FormatType format)
    {
        using var original = new WordDocument();
        original.AddSection().AddParagraph().AppendText("Edited contract text");
        using var source = new MemoryStream();
        original.Save(source, FormatType.Docx);
        source.Position = 0;
        var model = EditorDocument.Load(source, EditorFormat.Docx);
        using var json = JsonDocument.Parse(JsonConvert.SerializeObject(model));
        model.Dispose();
        var result = SyncfusionOfficeExporter.Export("contract" + extension, json.RootElement);
        using var output = new MemoryStream(result.Bytes);
        using var reopened = new WordDocument(output, format);
        Assert.Contains("Edited contract text", reopened.GetText());
        Assert.NotEmpty(result.MediaType);
    }

    [Theory]
    [InlineData(".xlsx")]
    [InlineData(".xls")]
    [InlineData(".csv")]
    public void Spreadsheet_export_accepts_browser_envelope_and_preserves_values(string extension)
    {
        using var json = JsonDocument.Parse("""
            {"jsonObject":{"Workbook":{"activeSheetIndex":0,"sheets":[{"name":"Sheet1","rows":[
                {"cells":[{"value":"Edited value","style":{"fontWeight":"bold"}},{"value":42},{"formula":"=B1*2","value":84}]}],"usedRange":{"rowIndex":0,"colIndex":2}}]}}}
            """);
        var result = SyncfusionOfficeExporter.Export("ledger" + extension, json.RootElement);
        using var output = new MemoryStream(result.Bytes);
        if (extension == ".csv")
        {
            var text = System.Text.Encoding.UTF8.GetString(result.Bytes);
            Assert.Contains("Edited value", text);
            Assert.Contains("42", text);
        }
        else
        {
            using var engine = new ExcelEngine();
            var workbook = engine.Excel.Workbooks.Open(output);
            Assert.Equal("Edited value", workbook.Worksheets[0].Range["A1"].Text);
            Assert.Equal(42, workbook.Worksheets[0].Range["B1"].Number);
            Assert.Equal("=B1*2", workbook.Worksheets[0].Range["C1"].Formula);
            Assert.True(workbook.Worksheets[0].Range["A1"].CellStyle.Font.Bold);
            Assert.Equal(extension == ".xls" ? ExcelVersion.Excel97to2003 : ExcelVersion.Xlsx, workbook.Version);
            workbook.Close();
        }
    }

    [Theory]
    [InlineData(".docm")]
    [InlineData(".dotm")]
    [InlineData(".xlsm")]
    [InlineData(".xlsb")]
    [InlineData(".pdf")]
    public void Unverified_formats_are_rejected_before_conversion(string extension)
    {
        using var json = JsonDocument.Parse("{}");
        Assert.Throws<NotSupportedException>(() => SyncfusionOfficeExporter.Export("file" + extension, json.RootElement));
    }
}
