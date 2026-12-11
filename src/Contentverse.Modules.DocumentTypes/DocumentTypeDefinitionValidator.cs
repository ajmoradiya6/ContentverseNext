using System.Globalization;
using System.Net.Mail;

namespace Contentverse.Modules.DocumentTypes;

public static class DocumentTypeDefinitionValidator
{
    public static void ValidateDraft(SaveDocumentTypeDraftCommand value)
    {
        RequireLength(value.TypeCode, "Document type code", 80);
        RequireLength(value.Name, "Document type name", 160);
        OptionalLength(value.Description, "Description", 1_000);
        OptionalLength(value.IconKey, "Icon key", 80);
        OptionalLength(value.NamingPattern, "Naming pattern", 500);

        if (value.MaximumDocumentSizeBytes is <= 0)
            throw new ArgumentException("Maximum document size must be greater than zero.");
        if (value.DocumentTypeId is not null && value.ExpectedRowVersion is null or <= 0)
            throw new ArgumentException("The current document type row version is required.");
        if (value.DocumentTypeId is null && value.ExpectedRowVersion is not null)
            throw new ArgumentException("A new document type cannot have an expected row version.");
        if (value.RoomScope == DocumentTypeRoomScope.SelectedRooms && (value.RoomIds?.Count ?? 0) == 0)
            throw new ArgumentException("Select at least one room or choose another room scope.");
        if ((value.RoomIds?.Count ?? 0) != (value.RoomIds?.Distinct().Count() ?? 0))
            throw new ArgumentException("Room assignments must be unique.");

        var fields = value.Fields ?? [];
        if (fields.Select(field => field.FieldId).Where(id => id.HasValue).Distinct().Count()
            != fields.Count(field => field.FieldId.HasValue))
            throw new ArgumentException("Metadata field identifiers must be unique.");
        if (fields.Select(field => NormalizeCode(field.FieldKey)).Distinct(StringComparer.OrdinalIgnoreCase).Count() != fields.Count)
            throw new ArgumentException("Metadata field keys must be unique.");
        if (fields.Select(field => field.Ordinal).Distinct().Count() != fields.Count)
            throw new ArgumentException("Metadata field positions must be unique.");

        foreach (var field in fields)
            ValidateField(field);

        // Drafts may be saved while an administrator is still adding the fields
        // referenced by the pattern. Publish/activation performs the strict
        // field-token check once the definition is complete.
        var naming = DocumentNamingPolicy.ValidatePattern(value.NamingPattern);
        if (!naming.IsValid)
            throw new ArgumentException(naming.Issues[0].Message);
    }

    public static void ValidateForActivation(DocumentTypeDefinition value)
    {
        ValidateDraft(new SaveDocumentTypeDraftCommand(
            value.DocumentTypeId,
            value.TenantId,
            value.TypeCode,
            value.Name,
            value.Description,
            value.IconKey,
            value.RoomScope,
            value.NamingPattern,
            value.AllowMultipleFiles,
            value.MaximumDocumentSizeBytes,
            value.DefaultWorkflowId,
            value.RoomIds,
            value.Fields.Select(field => new SaveDocumentMetadataFieldCommand(
                field.FieldId,
                field.FieldKey,
                field.Label,
                field.FieldType,
                field.Ordinal,
                field.IsRequired,
                field.IsSearchable,
                field.IsSensitive,
                field.UniquenessScope,
                field.DefaultValue,
                field.Options,
                field.HelpText,
                field.IsRetired)).ToArray(),
            value.RowVersion,
            "activation-validation"));

        var naming = DocumentNamingPolicy.ValidatePattern(
            value.NamingPattern,
            value.Fields
                .Where(field => !field.IsRetired)
                .Select(field => field.FieldKey)
                .ToArray());
        if (!naming.IsValid)
            throw new ArgumentException(naming.Issues[0].Message);
    }

    public static string NormalizeCode(string value)
    {
        var normalized = value.Trim().ToLowerInvariant().Replace(' ', '-');
        if (normalized.Any(character => !(char.IsLetterOrDigit(character) || character is '-' or '_')))
            throw new ArgumentException($"'{value}' contains unsupported characters.");
        return normalized;
    }

    private static void ValidateField(SaveDocumentMetadataFieldCommand field)
    {
        RequireLength(field.FieldKey, "Metadata field key", 80);
        RequireLength(field.Label, "Metadata field label", 160);
        OptionalLength(field.DefaultValue, $"Default value for '{field.Label}'", 2_000);
        OptionalLength(field.HelpText, $"Help text for '{field.Label}'", 1_000);

        var options = field.Options ?? [];
        if (options.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException($"Field '{field.Label}' contains an empty option.");
        if (options.Any(option => option.Trim().Length > 200))
            throw new ArgumentException($"Field '{field.Label}' contains an option longer than 200 characters.");
        if (options.Select(option => option.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != options.Count)
            throw new ArgumentException($"Field '{field.Label}' options must be unique.");
        if (field.FieldType is DocumentMetadataFieldType.Select or DocumentMetadataFieldType.MultiSelect && options.Count == 0)
            throw new ArgumentException($"Field '{field.Label}' requires at least one option.");
        if (field.FieldType is not (DocumentMetadataFieldType.Select or DocumentMetadataFieldType.MultiSelect) && options.Count > 0)
            throw new ArgumentException($"Field '{field.Label}' does not support configured options.");

        ValidateDefaultValue(field, options);
    }

    private static void ValidateDefaultValue(
        SaveDocumentMetadataFieldCommand field,
        IReadOnlyList<string> options)
    {
        if (string.IsNullOrWhiteSpace(field.DefaultValue)) return;
        var value = field.DefaultValue.Trim();

        var valid = field.FieldType switch
        {
            DocumentMetadataFieldType.Number or DocumentMetadataFieldType.Currency =>
                decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out _),
            DocumentMetadataFieldType.Date =>
                DateOnly.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
            DocumentMetadataFieldType.DateTime =>
                DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
            DocumentMetadataFieldType.Checkbox => bool.TryParse(value, out _),
            DocumentMetadataFieldType.Email => IsEmail(value),
            DocumentMetadataFieldType.Select =>
                options.Contains(value, StringComparer.OrdinalIgnoreCase),
            DocumentMetadataFieldType.AutoSequence => false,
            _ => true
        };

        if (!valid)
            throw new ArgumentException($"Default value for field '{field.Label}' is not valid for {field.FieldType}.");
    }

    private static bool IsEmail(string value)
    {
        try
        {
            return new MailAddress(value).Address.Equals(value, StringComparison.OrdinalIgnoreCase);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static void RequireLength(string? value, string label, int maximum)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException($"{label} is required.");
        if (value.Trim().Length > maximum)
            throw new ArgumentException($"{label} cannot exceed {maximum} characters.");
    }

    private static void OptionalLength(string? value, string label, int maximum)
    {
        if (value?.Trim().Length > maximum)
            throw new ArgumentException($"{label} cannot exceed {maximum} characters.");
    }
}
