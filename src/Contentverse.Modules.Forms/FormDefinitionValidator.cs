using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Contentverse.Modules.Forms;

public static partial class FormDefinitionValidator
{
    public const string CurrentSchemaVersion = "1.0";

    public static void Validate(CreateFormCommand command)
    {
        Require(command.TenantId, "Tenant", 200);
        ValidateCode(command.FormCode);
        Require(command.Name, "Form name", 160);
        Optional(command.Description, "Description", 1_000);
        if (command.StartMode == FormStartMode.Template)
            throw new FormValidationException("TemplateSelectionRequired", "Choose a reusable template before creating the form.");
    }

    public static void Validate(SaveFormDraftCommand command)
    {
        Require(command.TenantId, "Tenant", 200);
        Require(command.Name, "Form name", 160);
        Optional(command.Description, "Description", 1_000);
        if (command.ExpectedFormRowVersion <= 0 || command.ExpectedDraftRowVersion <= 0)
            throw new FormValidationException("RowVersionRequired", "The current form and draft row versions are required.");
        if (!string.Equals(command.SchemaVersion, CurrentSchemaVersion, StringComparison.Ordinal))
            throw new FormValidationException("SchemaVersionUnsupported", $"Form schema '{command.SchemaVersion}' is not supported.");
        ValidateJsonObject(command.Definition, "definition");
        FormSchemaRegistry.EnsureValid(command.Definition);
        ValidateJsonObject(command.Mapping, "mapping");
        ValidateJsonObject(command.AccessPolicy, "access policy");
        if (command.DocumentTypeId.HasValue != command.DocumentTypeRowVersion.HasValue)
            throw new FormValidationException("DocumentTypeVersionRequired", "Document Type and its current row version must be saved together.");
        if (command.WorkflowId.HasValue != command.WorkflowVersion.HasValue)
            throw new FormValidationException("WorkflowVersionRequired", "Workflow and its exact version must be saved together.");
        if (command.DestinationPattern?.Length > 1_000)
            throw new FormValidationException("DestinationPatternTooLong", "Destination path pattern cannot exceed 1,000 characters.");
    }

    public static void Validate(DuplicateFormCommand command)
    {
        Require(command.TenantId, "Tenant", 200);
        ValidateCode(command.FormCode);
        Require(command.Name, "Form name", 160);
        Optional(command.Description, "Description", 1_000);
    }

    public static void Validate(SaveFormTemplateCommand command)
    {
        Require(command.TenantId, "Tenant", 200);
        ValidateCode(command.TemplateCode);
        Require(command.Name, "Template name", 160);
        Optional(command.Description, "Description", 1_000);
        if (command.SourceFormId == Guid.Empty)
            throw new FormValidationException("SourceFormRequired", "A source form is required.");
        if (command.ExpectedFormRowVersion <= 0 || command.ExpectedDraftRowVersion <= 0)
            throw new FormValidationException("RowVersionRequired", "The current form and draft row versions are required.");
    }

    public static void Validate(CreateFormFromTemplateCommand command)
    {
        Require(command.TenantId, "Tenant", 200);
        if (command.TemplateId == Guid.Empty)
            throw new FormValidationException("TemplateRequired", "Choose a reusable template.");
        ValidateCode(command.FormCode);
        Require(command.Name, "Form name", 160);
        Optional(command.Description, "Description", 1_000);
    }

    public static string NormalizeCode(string value)
    {
        var normalized = value.Trim().ToLowerInvariant().Replace(' ', '-');
        ValidateCode(normalized);
        return normalized;
    }

    public static JsonDocument CreateInitialDefinition(string name, FormStartMode startMode) =>
        JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            schemaVersion = CurrentSchemaVersion,
            title = name.Trim(),
            pages = Array.Empty<object>(),
            rules = Array.Empty<object>(),
            pdfLayout = startMode == FormStartMode.UploadPdf ? new { status = "AwaitingTemplate" } : null
        }));

    public static string Hash(JsonElement definition)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(definition.GetRawText()));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static void ValidateCode(string value)
    {
        Require(value, "Form code", 80);
        if (!CodePattern().IsMatch(value.Trim()))
            throw new FormValidationException("FormCodeInvalid", "Form code may contain letters, numbers, hyphens, and underscores only.");
    }

    private static void ValidateJsonObject(JsonElement value, string label)
    {
        if (value.ValueKind != JsonValueKind.Object)
            throw new FormValidationException("DefinitionInvalid", $"Form {label} must be a JSON object.");
        if (value.GetRawText().Length > 2_000_000)
            throw new FormValidationException("DefinitionTooLarge", $"Form {label} is too large.");
    }

    private static void Require(string? value, string label, int maximum)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new FormValidationException("ValueRequired", $"{label} is required.");
        if (value.Trim().Length > maximum) throw new FormValidationException("ValueTooLong", $"{label} cannot exceed {maximum} characters.");
    }

    private static void Optional(string? value, string label, int maximum)
    {
        if (value?.Trim().Length > maximum) throw new FormValidationException("ValueTooLong", $"{label} cannot exceed {maximum} characters.");
    }

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();
}
