using System.Text.Json;
using Contentverse.Modules.DocumentTypes;

namespace Contentverse.Modules.DocumentTypes.Tests;

public sealed class DocumentMetadataValueValidatorTests
{
    [Fact]
    public void Applies_defaults_and_canonicalizes_typed_values()
    {
        var definition = Definition(
            Field("amount", DocumentMetadataFieldType.Currency, required: true),
            Field("approved", DocumentMetadataFieldType.Checkbox, defaultValue: "true"));

        var values = DocumentMetadataValueValidator.Validate(definition, [
            new("amount", JsonSerializer.Serialize("1200.50"))
        ]);

        Assert.Equal("1200.50", values.Single(item => item.FieldKey == "amount").ValueJson);
        Assert.Equal("true", values.Single(item => item.FieldKey == "approved").ValueJson);
    }

    [Fact]
    public void Rejects_missing_required_value()
    {
        var exception = Assert.Throws<DocumentMetadataValidationException>(() =>
            DocumentMetadataValueValidator.Validate(
                Definition(Field("invoice", DocumentMetadataFieldType.Text, required: true)),
                []));

        Assert.Contains("Invoice", exception.Message);
    }

    [Fact]
    public void Partial_validation_allows_ocr_to_supply_required_values_later()
    {
        var definition = Definition(
            Field("reportNumber", DocumentMetadataFieldType.Text, required: true),
            Field("department", DocumentMetadataFieldType.Text));

        var values = DocumentMetadataValueValidator.Validate(
            definition,
            [new("department", "\"Finance\"")],
            requireRequiredFields: false);

        var value = Assert.Single(values);
        Assert.Equal("department", value.FieldKey);
        Assert.Equal("\"Finance\"", value.ValueJson);
    }

    [Fact]
    public void Rejects_unknown_fields_and_invalid_options()
    {
        var definition = Definition(Field(
            "status", DocumentMetadataFieldType.Select, options: ["Pending", "Approved"]));

        Assert.Throws<DocumentMetadataValidationException>(() =>
            DocumentMetadataValueValidator.Validate(definition, [new("unknown", "\"value\"")]));
        Assert.Throws<DocumentMetadataValidationException>(() =>
            DocumentMetadataValueValidator.Validate(definition, [new("status", "\"Paid\"")]));
    }

    [Fact]
    public void Auto_sequence_is_deferred_to_transactional_persistence()
    {
        var values = DocumentMetadataValueValidator.Validate(
            Definition(Field("sequence", DocumentMetadataFieldType.AutoSequence, required: true)),
            []);

        Assert.Null(Assert.Single(values).ValueJson);
    }

    private static DocumentTypeDefinition Definition(params DocumentMetadataFieldDefinition[] fields) =>
        new(
            Guid.NewGuid(), "tenant", "invoice", DocumentTypeLifecycleStatus.Active, 4,
            "Invoice", null, null, DocumentTypeRoomScope.AllRooms, null, false, null, null,
            [], fields, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

    private static DocumentMetadataFieldDefinition Field(
        string key,
        DocumentMetadataFieldType type,
        bool required = false,
        string? defaultValue = null,
        IReadOnlyList<string>? options = null) =>
        new(
            Guid.NewGuid(), key, char.ToUpperInvariant(key[0]) + key[1..], type, 0,
            required, true, false, DocumentFieldUniquenessScope.None,
            defaultValue, options ?? [], null, false);
}
