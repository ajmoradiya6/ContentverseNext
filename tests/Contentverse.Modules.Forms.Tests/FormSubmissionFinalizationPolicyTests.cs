using System.Text.Json;
using Contentverse.Modules.DocumentTypes;
using Contentverse.Modules.Forms;
using Xunit;

namespace Contentverse.Modules.Forms.Tests;

public sealed class FormSubmissionFinalizationPolicyTests
{
    [Fact]
    public void Resolves_canonical_metadata_name_and_destination_from_frozen_submission()
    {
        var customer = Field("customer", "Customer", DocumentMetadataFieldType.Text, 0, required: true);
        var sequence = Field("sequence", "Sequence", DocumentMetadataFieldType.AutoSequence, 1, required: true);
        var submitted = Field("submitted", "Submitted", DocumentMetadataFieldType.Date, 2, required: true);
        var type = DocumentType([customer, sequence, submitted]);
        var lease = Lease(type, """
            {"fields":[
              {"fieldKey":"customer","sourceKind":"FormField","elementKey":"customer_name"},
              {"fieldKey":"sequence","sourceKind":"AutoSequence"},
              {"fieldKey":"submitted","sourceKind":"System","systemValue":"submittedAt"}
            ]}
            """, """{"customer_name":"Ada Corp"}""", "customers/{customer}/{sequence}");

        var plan = FormSubmissionFinalizationPolicy.Resolve(lease, type,
            new Dictionary<Guid, long> { [sequence.FieldId] = 42 });

        Assert.Equal("FORM-Ada Corp-42", plan.DocumentName);
        Assert.Equal(["customers", "Ada Corp", "42"], plan.DestinationSegments);
        Assert.Equal("42", plan.Classification.Metadata.Single(item => item.FieldKey == "sequence").ValueJson);
        Assert.Equal("\"2026-08-18\"", plan.Classification.Metadata.Single(item => item.FieldKey == "submitted").ValueJson);
    }

    [Fact]
    public void Changed_document_type_row_version_fails_closed()
    {
        var field = Field("customer", "Customer", DocumentMetadataFieldType.Text, 0, required: true);
        var type = DocumentType([field]);
        var lease = Lease(type, """{"fields":[{"fieldKey":"customer","sourceKind":"FormField","elementKey":"customer_name"}]}""",
            """{"customer_name":"Ada"}""", "customers/{customer}") with { DocumentTypeRowVersion = type.RowVersion - 1 };

        var error = Assert.Throws<FormValidationException>(() =>
            FormSubmissionFinalizationPolicy.Resolve(lease, type, new Dictionary<Guid, long>()));
        Assert.Equal("DocumentTypeChanged", error.Code);
    }

    [Fact]
    public void Supporting_files_follow_form_field_order_then_upload_time()
    {
        using var definition = JsonDocument.Parse("""
            {"pages":[{"elements":[
              {"elementKey":"identity","kind":"fileUpload"},
              {"elementKey":"evidence","kind":"fileUpload"}
            ]}]}
            """);
        var at = DateTimeOffset.UtcNow;
        var evidence = Upload("evidence", "evidence.pdf", at.AddMinutes(-2));
        var identityLater = Upload("identity", "back.pdf", at.AddMinutes(1));
        var identityFirst = Upload("identity", "front.pdf", at);

        var ordered = FormSubmissionFinalizationPolicy.OrderUploads(definition.RootElement,
            [evidence, identityLater, identityFirst]);

        Assert.Equal(["front.pdf", "back.pdf", "evidence.pdf"], ordered.Select(item => item.FileName));
    }

    private static DocumentMetadataFieldDefinition Field(string key, string label,
        DocumentMetadataFieldType type, int ordinal, bool required) => new(
        Guid.NewGuid(), key, label, type, ordinal, required, true, false,
        DocumentFieldUniquenessScope.None, null, [], null, false);

    private static DocumentTypeDefinition DocumentType(IReadOnlyList<DocumentMetadataFieldDefinition> fields) => new(
        Guid.NewGuid(), "tenant", "FORM", DocumentTypeLifecycleStatus.Active, 7,
        "Customer form", null, null, DocumentTypeRoomScope.AllRooms,
        "FORM-{customer}-{sequence}", true, 100_000_000, null, [], fields,
        DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

    private static FormFinalizationLease Lease(DocumentTypeDefinition type, string mapping,
        string answers, string destination)
    {
        using var definition = JsonDocument.Parse("""{"schemaVersion":"1.0","title":"Form","pages":[{"pageKey":"page_1","title":"Details","elements":[]}],"rules":[],"pdfLayout":null}""");
        using var mappingJson = JsonDocument.Parse(mapping);
        using var answersJson = JsonDocument.Parse(answers);
        return new(Guid.NewGuid(), "tenant", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 3,
            "Customer form", definition.RootElement.Clone(), new string('a', 64), mappingJson.RootElement.Clone(),
            answersJson.RootElement.Clone(), new DateTimeOffset(2026, 8, 18, 12, 0, 0, TimeSpan.Zero),
            "customer@example.test", true, Guid.NewGuid(), null, type.DocumentTypeId, type.RowVersion,
            null, null, destination, 1, Guid.NewGuid(), null, []);
    }

    private static FormFinalizationUpload Upload(string field, string name, DateTimeOffset createdAt) => new(
        Guid.NewGuid(), field, name, "application/pdf", 10, new string('a', 64),
        "primary", $"objects/{Guid.NewGuid():N}", "key", createdAt);
}
