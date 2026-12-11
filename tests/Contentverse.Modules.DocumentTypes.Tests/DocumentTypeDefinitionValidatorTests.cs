namespace Contentverse.Modules.DocumentTypes.Tests;

public sealed class DocumentTypeDefinitionValidatorTests
{
    [Fact]
    public void ValidateDraft_AcceptsValidDefinition()
    {
        var command = ValidCommand() with
        {
            Fields =
            [
                Field("invoice_number", DocumentMetadataFieldType.Text),
                Field("amount", DocumentMetadataFieldType.Currency, defaultValue: "1250.50", ordinal: 1)
            ]
        };

        DocumentTypeDefinitionValidator.ValidateDraft(command);
    }

    [Fact]
    public void ValidateDraft_RequiresRowVersionForExistingDefinition()
    {
        var command = ValidCommand() with
        {
            DocumentTypeId = Guid.NewGuid(),
            ExpectedRowVersion = null
        };

        var exception = Assert.Throws<ArgumentException>(
            () => DocumentTypeDefinitionValidator.ValidateDraft(command));

        Assert.Contains("row version", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ValidateDraft_RejectsDuplicateFieldKeysIgnoringCase()
    {
        var command = ValidCommand() with
        {
            Fields =
            [
                Field("invoice_number", DocumentMetadataFieldType.Text),
                Field("INVOICE_NUMBER", DocumentMetadataFieldType.Text, ordinal: 1)
            ]
        };

        Assert.Throws<ArgumentException>(
            () => DocumentTypeDefinitionValidator.ValidateDraft(command));
    }

    [Fact]
    public void ValidateDraft_RejectsSelectWithoutOptions()
    {
        var command = ValidCommand() with
        {
            Fields = [Field("status", DocumentMetadataFieldType.Select)]
        };

        Assert.Throws<ArgumentException>(
            () => DocumentTypeDefinitionValidator.ValidateDraft(command));
    }

    [Fact]
    public void ValidateDraft_RejectsInvalidTypedDefault()
    {
        var command = ValidCommand() with
        {
            Fields = [Field("amount", DocumentMetadataFieldType.Currency, defaultValue: "not-money")]
        };

        Assert.Throws<ArgumentException>(
            () => DocumentTypeDefinitionValidator.ValidateDraft(command));
    }

    [Fact]
    public void ValidateDraft_RejectsCrossTypeOptions()
    {
        var command = ValidCommand() with
        {
            Fields =
            [
                Field(
                    "invoice_number",
                    DocumentMetadataFieldType.Text,
                    options: ["One", "Two"])
            ]
        };

        Assert.Throws<ArgumentException>(
            () => DocumentTypeDefinitionValidator.ValidateDraft(command));
    }

    private static SaveDocumentTypeDraftCommand ValidCommand() =>
        new(
            null,
            "tenant-one",
            "vendor-invoice",
            "Vendor invoice",
            "Invoices received from vendors.",
            "file",
            DocumentTypeRoomScope.AllRooms,
            "{vendor}-{invoice_number}",
            true,
            25 * 1024 * 1024,
            null,
            [],
            [],
            null,
            "administrator");

    private static SaveDocumentMetadataFieldCommand Field(
        string key,
        DocumentMetadataFieldType type,
        string? defaultValue = null,
        int ordinal = 0,
        IReadOnlyList<string>? options = null) =>
        new(
            null,
            key,
            key.Replace('_', ' '),
            type,
            ordinal,
            false,
            true,
            false,
            DocumentFieldUniquenessScope.None,
            defaultValue,
            options,
            null,
            false);
}
