using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Newtonsoft.Json;
using Syncfusion.EJ2.DocumentEditor;
using Syncfusion.EJ2.Spreadsheet;

namespace Contentverse.Api;

internal interface IOfficePreviewConverter
{
    bool IsConfigured { get; }
    ValueTask<OfficePreviewPayload> ConvertAsync(
        Stream source,
        string fileName,
        string handler,
        CancellationToken cancellationToken);
}

internal sealed record OfficePreviewPayload(string Schema, JsonElement Content, bool CanEdit = false);

internal sealed class SyncfusionOfficePreviewConverter(bool isConfigured) : IOfficePreviewConverter
{
    public bool IsConfigured { get; } = isConfigured;

    public ValueTask<OfficePreviewPayload> ConvertAsync(
        Stream source,
        string fileName,
        string handler,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return handler switch
        {
            "SyncfusionDocument" => ValueTask.FromResult(ConvertDocument(source, fileName)),
            "SyncfusionSpreadsheet" => ValueTask.FromResult(ConvertSpreadsheet(source, fileName)),
            _ => throw new NotSupportedException("This file does not have an Office preview adapter.")
        };
    }

    private static OfficePreviewPayload ConvertDocument(Stream source, string fileName)
    {
        var document = WordDocument.Load(source, ResolveWordFormat(fileName));
        try
        {
            var json = JsonConvert.SerializeObject(document);
            return CreatePayload("contentverse.office.document.v1", json);
        }
        finally
        {
            document.Dispose();
        }
    }

    private static OfficePreviewPayload ConvertSpreadsheet(Stream source, string fileName)
    {
        var formFile = new FormFile(source, 0, source.Length, "file", Path.GetFileName(fileName))
        {
            Headers = new HeaderDictionary(),
            ContentType = ResolveSpreadsheetMediaType(fileName)
        };
        var json = Workbook.Open(new OpenRequest { File = formFile });
        return CreatePayload("contentverse.office.spreadsheet.v1", json);
    }

    private static OfficePreviewPayload CreatePayload(string schema, string json)
    {
        using var parsed = JsonDocument.Parse(json);
        return new OfficePreviewPayload(schema, parsed.RootElement.Clone());
    }

    private static FormatType ResolveWordFormat(string fileName) =>
        Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".doc" or ".dot" => FormatType.Doc,
            ".docx" or ".docm" or ".dotx" or ".dotm" => FormatType.Docx,
            ".rtf" => FormatType.Rtf,
            _ => throw new NotSupportedException("This Word file format is not supported for preview.")
        };

    private static string ResolveSpreadsheetMediaType(string fileName) =>
        Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".csv" => "text/csv",
            ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            ".xlsm" => "application/vnd.ms-excel.sheet.macroEnabled.12",
            ".xlsb" => "application/vnd.ms-excel.sheet.binary.macroEnabled.12",
            _ => "application/vnd.ms-excel"
        };
}
