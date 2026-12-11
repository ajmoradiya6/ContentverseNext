using System.Globalization;
using System.Net.Mail;
using System.Text.Json;

namespace Contentverse.Modules.DocumentTypes;

public static class DocumentMetadataValueValidator
{
    public static IReadOnlyList<ValidatedDocumentMetadataValue> Validate(
        DocumentTypeDefinition definition,
        IReadOnlyList<DocumentMetadataInput> input,
        bool requireRequiredFields = true)
    {
        if (definition.LifecycleStatus != DocumentTypeLifecycleStatus.Active)
            throw new DocumentMetadataValidationException("Select an active Document Type.");

        var supplied = input.ToDictionary(
            item => item.FieldKey.Trim(),
            item => item.ValueJson,
            StringComparer.OrdinalIgnoreCase);
        if (supplied.Count != input.Count)
            throw new DocumentMetadataValidationException("Metadata field values must be unique.");

        var activeFields = definition.Fields.Where(field => !field.IsRetired).OrderBy(field => field.Ordinal).ToArray();
        var knownKeys = activeFields.Select(field => field.FieldKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unknown = supplied.Keys.FirstOrDefault(key => !knownKeys.Contains(key));
        if (unknown is not null)
            throw new DocumentMetadataValidationException($"Metadata field '{unknown}' is not part of the selected Document Type.");

        var results = new List<ValidatedDocumentMetadataValue>(activeFields.Length);
        foreach (var field in activeFields)
        {
            var wasSupplied = supplied.TryGetValue(field.FieldKey, out var json);
            if (!wasSupplied && !requireRequiredFields) continue;
            if (requireRequiredFields && string.IsNullOrWhiteSpace(json) && !string.IsNullOrWhiteSpace(field.DefaultValue))
                json = DefaultToJson(field);

            if (field.FieldType == DocumentMetadataFieldType.AutoSequence)
            {
                results.Add(ToResult(field, null, null));
                continue;
            }

            if (string.IsNullOrWhiteSpace(json) || IsEmptyJson(json))
            {
                if (requireRequiredFields && field.IsRequired)
                    throw new DocumentMetadataValidationException($"'{field.Label}' is required.");
                continue;
            }

            var (canonicalJson, normalized) = ValidateValue(field, json);
            results.Add(ToResult(field, canonicalJson, normalized));
        }
        return results;
    }

    private static ValidatedDocumentMetadataValue ToResult(
        DocumentMetadataFieldDefinition field,
        string? valueJson,
        string? normalized) =>
        new(
            field.FieldId,
            field.FieldKey,
            field.Label,
            field.FieldType,
            valueJson,
            field.IsSearchable,
            field.IsSensitive,
            field.UniquenessScope,
            normalized);

    private static (string Json, string Normalized) ValidateValue(
        DocumentMetadataFieldDefinition field,
        string input)
    {
        try
        {
            using var document = JsonDocument.Parse(input);
            var element = document.RootElement;
            return field.FieldType switch
            {
                DocumentMetadataFieldType.Number or DocumentMetadataFieldType.Currency =>
                    DecimalValue(field, element),
                DocumentMetadataFieldType.Date => DateValue(field, element),
                DocumentMetadataFieldType.DateTime => DateTimeValue(field, element),
                DocumentMetadataFieldType.Checkbox => BooleanValue(field, element),
                DocumentMetadataFieldType.Select => SelectValue(field, element),
                DocumentMetadataFieldType.MultiSelect => MultiSelectValue(field, element),
                DocumentMetadataFieldType.Email => EmailValue(field, element),
                DocumentMetadataFieldType.Text or DocumentMetadataFieldType.MultilineText or DocumentMetadataFieldType.User =>
                    TextValue(field, element),
                _ => throw Invalid(field)
            };
        }
        catch (JsonException)
        {
            throw Invalid(field);
        }
    }

    private static (string, string) TextValue(DocumentMetadataFieldDefinition field, JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String) throw Invalid(field);
        var text = value.GetString()?.Trim() ?? "";
        var maximum = field.FieldType == DocumentMetadataFieldType.MultilineText ? 20_000 : 4_000;
        if (text.Length == 0 || text.Length > maximum) throw Invalid(field);
        return (JsonSerializer.Serialize(text), text.ToLowerInvariant());
    }

    private static (string, string) EmailValue(DocumentMetadataFieldDefinition field, JsonElement value)
    {
        var (json, normalized) = TextValue(field, value);
        try
        {
            var address = new MailAddress(JsonSerializer.Deserialize<string>(json)!);
            if (!address.Address.Equals(JsonSerializer.Deserialize<string>(json), StringComparison.OrdinalIgnoreCase))
                throw Invalid(field);
            return (json, normalized);
        }
        catch (FormatException)
        {
            throw Invalid(field);
        }
    }

    private static (string, string) DecimalValue(DocumentMetadataFieldDefinition field, JsonElement value)
    {
        var raw = value.ValueKind == JsonValueKind.Number ? value.GetRawText()
            : value.ValueKind == JsonValueKind.String ? value.GetString()
            : null;
        if (!decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var number))
            throw Invalid(field);
        var normalized = number.ToString(CultureInfo.InvariantCulture);
        return (normalized, normalized);
    }

    private static (string, string) DateValue(DocumentMetadataFieldDefinition field, JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String ||
            !DateOnly.TryParseExact(value.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            throw Invalid(field);
        var normalized = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return (JsonSerializer.Serialize(normalized), normalized);
    }

    private static (string, string) DateTimeValue(DocumentMetadataFieldDefinition field, JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String ||
            !DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var date))
            throw Invalid(field);
        var normalized = date.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
        return (JsonSerializer.Serialize(normalized), normalized);
    }

    private static (string, string) BooleanValue(DocumentMetadataFieldDefinition field, JsonElement value)
    {
        if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw Invalid(field);
        var normalized = value.GetBoolean() ? "true" : "false";
        return (normalized, normalized);
    }

    private static (string, string) SelectValue(DocumentMetadataFieldDefinition field, JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String) throw Invalid(field);
        var selected = value.GetString()?.Trim();
        var option = field.Options.FirstOrDefault(item => item.Equals(selected, StringComparison.OrdinalIgnoreCase));
        if (option is null) throw Invalid(field);
        return (JsonSerializer.Serialize(option), option.ToLowerInvariant());
    }

    private static (string, string) MultiSelectValue(DocumentMetadataFieldDefinition field, JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array) throw Invalid(field);
        var selected = value.EnumerateArray().Select(item => item.ValueKind == JsonValueKind.String ? item.GetString()?.Trim() : null).ToArray();
        if (selected.Length == 0 || selected.Any(string.IsNullOrWhiteSpace) ||
            selected.Distinct(StringComparer.OrdinalIgnoreCase).Count() != selected.Length)
            throw Invalid(field);
        var canonical = selected.Select(item =>
            field.Options.FirstOrDefault(option => option.Equals(item, StringComparison.OrdinalIgnoreCase))
            ?? throw Invalid(field)).ToArray();
        return (
            JsonSerializer.Serialize(canonical),
            string.Join('\u001f', canonical.Select(item => item.ToLowerInvariant()).Order(StringComparer.Ordinal)));
    }

    private static bool IsEmptyJson(string json)
    {
        try
        {
            using var value = JsonDocument.Parse(json);
            return value.RootElement.ValueKind == JsonValueKind.Null ||
                   value.RootElement.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(value.RootElement.GetString()) ||
                   value.RootElement.ValueKind == JsonValueKind.Array && value.RootElement.GetArrayLength() == 0;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string DefaultToJson(DocumentMetadataFieldDefinition field)
    {
        var value = field.DefaultValue!.Trim();
        return field.FieldType switch
        {
            DocumentMetadataFieldType.Number or DocumentMetadataFieldType.Currency => value,
            DocumentMetadataFieldType.Checkbox => value.ToLowerInvariant(),
            DocumentMetadataFieldType.MultiSelect => JsonSerializer.Serialize(
                value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)),
            _ => JsonSerializer.Serialize(value)
        };
    }

    private static DocumentMetadataValidationException Invalid(DocumentMetadataFieldDefinition field)
        => new($"'{field.Label}' is not valid for {field.FieldType}.");
}
