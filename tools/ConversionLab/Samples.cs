using System.Text;
using Syncfusion.DocIO;
using Syncfusion.DocIO.DLS;
using Syncfusion.Drawing;
using Syncfusion.Pdf;
using Syncfusion.Pdf.Graphics;
using Syncfusion.Pdf.Parsing;
using Syncfusion.XlsIO;

namespace ConversionLab;
internal static class Samples
{
    internal static (byte[] Bytes, string Name)? Create(string name)
    {
        using var stream = new MemoryStream();
        switch (name)
        {
            case "word":
                using (var doc = new WordDocument())
                {
                    var section = doc.AddSection();
                    var title = section.AddParagraph().AppendText("Conversion Lab / Word sample");
                    title.CharacterFormat.FontSize = 22;
                    section.AddParagraph().AppendText("This synthetic document tests text, pagination, and a simple table. Compare the PDF with the original before evaluating real documents.");
                    var table = section.AddTable(); table.ResetCells(3, 2);
                    table[0, 0].AddParagraph().AppendText("Item"); table[0, 1].AddParagraph().AppendText("Amount");
                    table[1, 0].AddParagraph().AppendText("Scanning"); table[1, 1].AddParagraph().AppendText("125.00");
                    table[2, 0].AddParagraph().AppendText("Storage"); table[2, 1].AddParagraph().AppendText("45.00");
                    doc.Save(stream, FormatType.Docx);
                }
                return (stream.ToArray(), "sample-contract.docx");
            case "excel":
                using (var engine = new ExcelEngine())
                {
                    engine.Excel.DefaultVersion = ExcelVersion.Xlsx;
                    var workbook = engine.Excel.Workbooks.Create(2);
                    for (var i = 0; i < 2; i++)
                    {
                        var sheet = workbook.Worksheets[i];
                        sheet.Range["A1"].Text = "Conversion Lab / Sheet " + (i + 1);
                        sheet.Range["A2"].Text = "Quantity"; sheet.Range["B2"].Number = 12;
                        sheet.Range["A3"].Text = "Unit price"; sheet.Range["B3"].Number = 25;
                        sheet.Range["A4"].Text = "Total"; sheet.Range["B4"].Formula = "=B2*B3";
                        sheet.UsedRange.AutofitColumns();
                    }
                    workbook.SaveAs(stream); workbook.Close();
                }
                return (stream.ToArray(), "sample-workbook.xlsx");
            case "email":
                return (Encoding.UTF8.GetBytes("From: Demo Sender <sender@example.com>\r\nTo: Demo Reviewer <reviewer@example.com>\r\nDate: Thu, 17 Sep 2026 10:00:00 -0500\r\nSubject: Conversion Lab / Review request\r\nMIME-Version: 1.0\r\nContent-Type: text/plain; charset=utf-8\r\n\r\nPlease review the attached report.\r\nThis is a synthetic email with no attachments.\r\nThe conversion lab uses a text-only email layout.\r\n"), "sample-message.eml");
            case "pdf":
                using (var pdf = new PdfDocument())
                {
                    for (var i = 1; i <= 2; i++) pdf.Pages.Add().Graphics.DrawString("PDF baseline / Page " + i,
                        new PdfStandardFont(PdfFontFamily.Helvetica, 24), PdfBrushes.Black, new PointF(25, 50));
                    return (Converter.Save(pdf), "sample-original.pdf");
                }
            case "tiff":
            case "tiffmulti":
            case "png":
            case "jpeg":
                var file = Path.Combine(AppContext.BaseDirectory, "samples", name switch { "tiff" => "sample-scan.tiff", "tiffmulti" => "sample-multipage.tiff", "png" => "sample-chart.png", _ => "sample-image.jpg" });
                return File.Exists(file) ? (File.ReadAllBytes(file), Path.GetFileName(file)) : null;
            default: return null;
        }
    }
    internal static void Verify(string directory)
    {
        Directory.CreateDirectory(directory);
        var count = 0;
        foreach (var name in new[] { "pdf", "word", "excel", "email", "tiff", "tiffmulti", "png", "jpeg" })
        {
            var sample = Create(name) ?? throw new Exception("Missing sample: " + name);
            File.WriteAllBytes(Path.Combine(directory, sample.Name), sample.Bytes);
            foreach (var compact in new[] { false, true })
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var result = Converter.Convert(sample.Bytes, sample.Name, compact);
                using var pdf = new PdfLoadedDocument(result.Pdf);
                if (pdf.Pages.Count < 1 || ((name == "pdf" || name == "tiffmulti") && pdf.Pages.Count != 2) || (name == "excel" && pdf.Pages.Count < 2)) throw new Exception("Invalid page count: " + name);
                if (name == "pdf" && !compact && !result.Pdf.SequenceEqual(sample.Bytes)) throw new Exception("PDF baseline bytes changed.");
                File.WriteAllBytes(Path.Combine(directory, Path.GetFileNameWithoutExtension(sample.Name) + (compact ? "-compact.pdf" : "-standard.pdf")), result.Pdf);
                Console.WriteLine($"PASS {sample.Name} / {(compact ? "compact" : "standard")}: {sample.Bytes.Length} -> {result.Pdf.Length} bytes; {result.Pages} pages; {watch.ElapsedMilliseconds} ms");
                count++;
            }
        }
        try { Converter.Convert([1,2,3], "file.djvu", false); throw new Exception("Unsupported format accepted."); }
        catch (NotSupportedException) { count++; }
        Console.WriteLine($"PASS {count} conversion checks. Synthetic outputs: {directory}");
    }
}
