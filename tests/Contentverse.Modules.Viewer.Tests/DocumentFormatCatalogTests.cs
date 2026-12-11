using Contentverse.Modules.Viewer;
using Xunit;

namespace Contentverse.Modules.Viewer.Tests;

public sealed class DocumentFormatCatalogTests
{
    private readonly DocumentFormatCatalog catalog = new();

    [Theory]
    [InlineData("photo.jpg", "image/jpeg", DocumentFormatHandler.BrowserImage)]
    [InlineData("notes.log", "text/plain", DocumentFormatHandler.BrowserText)]
    [InlineData("data.xml", "application/xml", DocumentFormatHandler.BrowserText)]
    [InlineData("page.html", "text/html", DocumentFormatHandler.BrowserText)]
    [InlineData("recording.mp4", "video/mp4", DocumentFormatHandler.BrowserVideo)]
    [InlineData("bundle.zip", "application/zip", DocumentFormatHandler.BrowserArchive)]
    public void BrowserNativeFormatsResolveToRegisteredHandlers(
        string fileName,
        string mediaType,
        DocumentFormatHandler expected)
    {
        var definition = catalog.Resolve(fileName, mediaType);

        Assert.Equal(expected, definition.Handler);
        Assert.True(definition.Actions.Preview);
        Assert.False(definition.RequiresServerPreparation);
    }

    [Theory]
    [InlineData("contract.docx", DocumentFormatHandler.SyncfusionDocument)]
    [InlineData("ledger.xlsx", DocumentFormatHandler.SyncfusionSpreadsheet)]
    [InlineData("export.csv", DocumentFormatHandler.SyncfusionSpreadsheet)]
    public void OfficeFormatsResolveToServerPreparedSyncfusionPreview(
        string fileName,
        DocumentFormatHandler expected)
    {
        var definition = catalog.Resolve(fileName, null);

        Assert.Equal(expected, definition.Handler);
        Assert.True(definition.Actions.Preview);
        Assert.True(definition.RequiresServerPreparation);
        Assert.True(definition.Actions.Edit);
    }

    [Theory]
    [InlineData("slides.pptx")]
    [InlineData("drawing.dwg")]
    [InlineData("assembly.sldasm")]
    [InlineData("document.odt")]
    [InlineData("workbook.ods")]
    public void DeferredFormatsRemainDownloadOnly(string fileName)
    {
        var definition = catalog.Resolve(fileName, null);

        Assert.Equal(DocumentFormatHandler.DownloadOnly, definition.Handler);
        Assert.False(definition.Actions.Preview);
        Assert.True(definition.Actions.Download);
    }
    [Theory]
    [InlineData("a.doc", true)]
    [InlineData("a.docx", true)]
    [InlineData("a.dot", true)]
    [InlineData("a.dotx", true)]
    [InlineData("a.rtf", true)]
    [InlineData("a.xls", true)]
    [InlineData("a.XLSX", true)]
    [InlineData("a.csv", true)]
    [InlineData("a.docm", false)]
    [InlineData("a.dotm", false)]
    [InlineData("a.xlsm", false)]
    [InlineData("a.xlsb", false)]
    [InlineData("a.html", false)]
    [InlineData("a.tiff", true)]
    [InlineData("a.png", true)]
    [InlineData("a.msg", true)]
    [InlineData("a.eml", true)]
    [InlineData("a.ccit", true)]
    public async Task Editing_requires_supported_export_or_pdf_copy_and_permission(string name, bool editable)
    {
        var service = new DocumentCapabilityService(catalog, new NoOpDocumentFormatPolicyRepository());
        var request = new DocumentCapabilityRequest("tenant", null, name, null, 100, true);
        Assert.Equal(editable, (await service.ResolveAsync(request)).Actions.Edit.Allowed);
        Assert.False((await service.ResolveAsync(request with { CanManageDocuments = false })).Actions.Edit.Allowed);
    }
    [Theory]
    [InlineData("edit")]
    [InlineData("upload")]
    [InlineData("size")]
    public async Task Office_editing_respects_effective_policy(string restriction)
    {
        var policy = new DocumentFormatPolicy("tenant", null, "word",
            restriction == "upload" ? false : null,
            restriction == "size" ? 10 : null,
            restriction == "edit" ? new Dictionary<string, bool> { ["edit"] = false } : new Dictionary<string, bool>(), 1);
        var service = new DocumentCapabilityService(catalog, new FixedPolicy(policy));
        var result = await service.ResolveAsync(new("tenant", null, "file.doc", null, 100, true));
        Assert.False(result.Actions.Edit.Allowed);
    }

    private sealed class FixedPolicy(DocumentFormatPolicy policy) : IDocumentFormatPolicyRepository
    {
        public ValueTask<DocumentFormatPolicy?> ResolveAsync(string tenantId, Guid? roomId,
            string formatCode, CancellationToken cancellationToken = default) => ValueTask.FromResult<DocumentFormatPolicy?>(policy);
    }
}
