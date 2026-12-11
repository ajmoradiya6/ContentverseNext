using System.Text.Json;
using Contentverse.Modules.DocumentTypes;
using Contentverse.Modules.Forms;
using Contentverse.Modules.Repository;
using Xunit;

namespace Contentverse.Modules.Forms.Tests;

public sealed class FormPublicationValidatorTests
{
    [Fact]
    public void Review_ResolvesGovernedNameAndDestinationForValidMapping()
    {
        var field = Field("policyNumber", required: true);
        var type = Type(field, "Claim-{policyNumber}-{submissionReference}");
        var form = Form(type, """{"schemaVersion":"1.0","fields":[{"fieldKey":"policyNumber","sourceKind":"FormField","elementKey":"policy"}]}""", "Claims/{policyNumber}");

        var review = FormPublicationValidator.Review(form, type, Folder(form.Draft!.RoomId!.Value), [], Json("{}"), "Claims", "Incoming");

        Assert.True(review.CanPublish);
        Assert.Equal("Claim-Sample Policy Number-FRM-2026-000001", review.DocumentNamePreview);
        Assert.Equal(["Incoming", "Claims", "Sample Policy Number"], review.DestinationPreview);
    }

    [Fact]
    public void Review_RejectsSensitiveFieldInRepositoryPath()
    {
        var field = Field("ssn", required: true) with { IsSensitive = true };
        var type = Type(field, "Claim-{submissionReference}");
        var form = Form(type, """{"schemaVersion":"1.0","fields":[{"fieldKey":"ssn","sourceKind":"Fixed","fixedValue":"111-22-3333"}]}""", "People/{ssn}");

        var review = FormPublicationValidator.Review(form, type, Folder(form.Draft!.RoomId!.Value), [], Json("{}"));

        Assert.False(review.CanPublish);
        Assert.Contains(review.Diagnostics, issue => issue.Code == "SensitivePathField");
    }

    [Fact]
    public void Review_RejectsUploadsWhenDocumentTypeIsSingleItem()
    {
        var field = Field("policyNumber", required: false);
        var type = Type(field, "Claim-{submissionReference}") with { AllowMultipleFiles = false };
        var form = Form(type, """{"schemaVersion":"1.0","fields":[]}""", null, includeUpload: true);

        var review = FormPublicationValidator.Review(form, type, null, [], Json("{}"));

        Assert.False(review.CanPublish);
        Assert.Contains(review.Diagnostics, issue => issue.Code == "MultipleFilesNotAllowed");
    }

    private static FormDefinition Form(DocumentTypeDefinition type, string mapping, string? path, bool includeUpload = false)
    {
        var room = Guid.NewGuid(); var version = Guid.NewGuid(); var now = DateTimeOffset.UtcNow;
        var upload = includeUpload ? ",{" + "\"elementKey\":\"files\",\"kind\":\"fileUpload\",\"label\":\"Files\",\"upload\":{\"maximumFiles\":2,\"maximumBytesPerFile\":1000,\"allowedMediaTypes\":[\"application/pdf\"]}}" : "";
        var definition = Json($$"""{"schemaVersion":"1.0","title":"Claim","pages":[{"pageKey":"page1","title":"Claim","elements":[{"elementKey":"policy","kind":"shortText","label":"Policy Number"}{{upload}}]}],"rules":[],"pdfLayout":null}""");
        var draft = new FormVersionDefinition(version, 1, FormVersionLifecycle.Draft, "1.0", definition,
            FormDefinitionValidator.Hash(definition), null, room, null, type.DocumentTypeId, type.RowVersion,
            null, null, path, Json(mapping), Json("""{"accessMode":"Public"}"""), 1, now, now);
        return new(Guid.NewGuid(), "tenant", "claim", "Claim", null, FormLifecycleStatus.DraftOnly,
            version, null, 1, draft, now, now);
    }

    private static DocumentMetadataFieldDefinition Field(string key, bool required) => new(Guid.NewGuid(), key,
        key == "ssn" ? "SSN" : "Policy Number", DocumentMetadataFieldType.Text, 0, required, true, false,
        DocumentFieldUniquenessScope.None, null, [], null, false);

    private static DocumentTypeDefinition Type(DocumentMetadataFieldDefinition field, string pattern) => new(
        Guid.NewGuid(), "tenant", "CLAIM", DocumentTypeLifecycleStatus.Active, 7, "Claim", null, null,
        DocumentTypeRoomScope.AllRooms, pattern, true, 10_000_000, null, [], [field],
        DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

    private static RepositoryFolderRecord Folder(Guid roomId) => new(Guid.NewGuid(), roomId, null, "Incoming",
        "Active", 1, "user", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, 0, 0);

    private static JsonElement Json(string value) { using var document = JsonDocument.Parse(value); return document.RootElement.Clone(); }
}
