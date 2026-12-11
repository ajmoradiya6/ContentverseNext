using System.Text.Json;
using System.Text.RegularExpressions;

namespace Contentverse.Modules.Forms;

public enum FormSchemaIssueSeverity { Error, Warning }

public sealed record FormSchemaValidationIssue(
    string Code,
    string Path,
    string Message,
    FormSchemaIssueSeverity Severity = FormSchemaIssueSeverity.Error);

public sealed record FormSchemaValidationResult(IReadOnlyList<FormSchemaValidationIssue> Issues)
{
    public bool IsValid => Issues.All(issue => issue.Severity != FormSchemaIssueSeverity.Error);
}

public static partial class FormSchemaRegistry
{
    public static IReadOnlySet<string> SupportedVersions { get; } =
        new HashSet<string>(StringComparer.Ordinal) { FormDefinitionValidator.CurrentSchemaVersion };

    private static readonly HashSet<string> SupportedKinds = new(StringComparer.Ordinal)
    {
        "shortText", "longText", "number", "currency", "date", "dateTime", "email", "phone",
        "dropdown", "radioGroup", "checkboxGroup", "yesNo", "fileUpload", "signature", "initials",
        "consent", "heading", "instructions", "section", "pageBreak"
    };

    private static readonly HashSet<string> ChoiceKinds = new(StringComparer.Ordinal)
        { "dropdown", "radioGroup", "checkboxGroup" };

    private static readonly HashSet<string> RuleEffects = new(StringComparer.Ordinal)
        { "Show", "Hide", "Enable", "Disable", "Required", "Optional" };

    private static readonly HashSet<string> RuleOperators = new(StringComparer.Ordinal)
        { "Equals", "NotEquals", "IsEmpty", "IsNotEmpty", "Contains" };

    public static FormSchemaValidationResult Validate(JsonElement definition)
    {
        var issues = new List<FormSchemaValidationIssue>();
        if (definition.ValueKind != JsonValueKind.Object)
            return new([new("DefinitionObjectRequired", "$", "The form definition must be a JSON object.")]);

        var schema = Text(definition, "schemaVersion");
        if (!string.Equals(schema, FormDefinitionValidator.CurrentSchemaVersion, StringComparison.Ordinal))
            issues.Add(new("SchemaVersionUnsupported", "$.schemaVersion", $"Form schema '{schema ?? "(missing)"}' is not supported."));
        RequiredText(definition, "title", "$.title", 160, issues);

        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var inputKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var elementPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!definition.TryGetProperty("pages", out var pages) || pages.ValueKind != JsonValueKind.Array)
            issues.Add(new("PagesArrayRequired", "$.pages", "Pages must be an array."));
        else
        {
            if (pages.GetArrayLength() > 20) issues.Add(new("PageLimitExceeded", "$.pages", "A form can contain at most 20 pages."));
            var pageKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var elementCount = 0;
            var pageIndex = 0;
            foreach (var page in pages.EnumerateArray())
            {
                var pagePath = $"$.pages[{pageIndex}]";
                if (page.ValueKind != JsonValueKind.Object) { issues.Add(new("PageObjectRequired", pagePath, "Each page must be an object.")); pageIndex++; continue; }
                ValidateKey(page, "pageKey", pagePath + ".pageKey", pageKeys, issues);
                RequiredText(page, "title", pagePath + ".title", 160, issues);
                if (!page.TryGetProperty("elements", out var elements) || elements.ValueKind != JsonValueKind.Array)
                    issues.Add(new("ElementsArrayRequired", pagePath + ".elements", "Page elements must be an array."));
                else
                {
                    var elementIndex = 0;
                    foreach (var element in elements.EnumerateArray())
                    {
                        elementCount++;
                        var path = $"{pagePath}.elements[{elementIndex}]";
                        ValidateElement(element, path, keys, inputKeys, elementPaths, issues);
                        elementIndex++;
                    }
                }
                pageIndex++;
            }
            if (elementCount > 200) issues.Add(new("ElementLimitExceeded", "$.pages", "A form can contain at most 200 elements."));
        }

        ValidateRules(definition, keys, inputKeys, elementPaths, issues);
        ValidatePdfLayout(definition, inputKeys, issues);
        return new(issues);
    }

    public static JsonElement MigrateToCurrent(JsonElement definition)
    {
        var schema = definition.ValueKind == JsonValueKind.Object ? Text(definition, "schemaVersion") : null;
        if (!SupportedVersions.Contains(schema ?? string.Empty))
            throw new FormValidationException("SchemaMigrationUnavailable", $"No migration is registered for form schema '{schema ?? "(missing)"}'.");
        return definition.Clone();
    }

    public static void EnsureValid(JsonElement definition)
    {
        var result = Validate(definition);
        var error = result.Issues.FirstOrDefault(issue => issue.Severity == FormSchemaIssueSeverity.Error);
        if (error is not null) throw new FormValidationException(error.Code, error.Message);
    }

    private static void ValidateElement(JsonElement element, string path, ISet<string> keys,
        ISet<string> inputKeys, IDictionary<string, string> elementPaths, ICollection<FormSchemaValidationIssue> issues)
    {
        if (element.ValueKind != JsonValueKind.Object) { issues.Add(new("ElementObjectRequired", path, "Each element must be an object.")); return; }
        var key = ValidateKey(element, "elementKey", path + ".elementKey", keys, issues);
        var kind = Text(element, "kind");
        if (kind is null || !SupportedKinds.Contains(kind))
            issues.Add(new("ElementKindUnsupported", path + ".kind", $"Element kind '{kind ?? "(missing)"}' is not supported."));
        if (key is not null) elementPaths[key] = path;
        var isStatic = kind is "heading" or "instructions" or "section" or "pageBreak";
        if (isStatic)
        {
            if (kind != "pageBreak") RequiredText(element, kind == "instructions" ? "content" : "label", path, 2_000, issues);
        }
        else
        {
            RequiredText(element, "label", path + ".label", 300, issues);
            if (key is not null) inputKeys.Add(key);
        }
        if (kind is not null && ChoiceKinds.Contains(kind)) ValidateOptions(element, path, issues);
        if (kind == "fileUpload" && element.TryGetProperty("upload", out var upload))
        {
            if (upload.ValueKind != JsonValueKind.Object) issues.Add(new("UploadSettingsInvalid", path + ".upload", "Upload settings must be an object."));
            else if (upload.TryGetProperty("maximumFiles", out var maximumFiles) &&
                     (!maximumFiles.TryGetInt32(out var count) || count is < 1 or > 50))
                issues.Add(new("MaximumFilesInvalid", path + ".upload.maximumFiles", "Maximum files must be between 1 and 50."));
        }
        if (element.TryGetProperty("validation", out var validation)) ValidateElementValidation(validation, path + ".validation", issues);
        if (element.TryGetProperty("required", out var required) && required.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            issues.Add(new("RequiredFlagInvalid", path + ".required", "Required must be true or false."));
    }

    private static void ValidateElementValidation(JsonElement validation, string path, ICollection<FormSchemaValidationIssue> issues)
    {
        if (validation.ValueKind != JsonValueKind.Object)
        {
            issues.Add(new("FieldValidationInvalid", path, "Field validation settings must be an object."));
            return;
        }
        var minimum = Number(validation, "minimum", path, issues);
        var maximum = Number(validation, "maximum", path, issues);
        if (minimum.HasValue && maximum.HasValue && minimum > maximum)
            issues.Add(new("FieldValidationRangeInvalid", path, "Minimum cannot be greater than maximum."));
        var minimumLength = Integer(validation, "minimumLength", path, issues);
        var maximumLength = Integer(validation, "maximumLength", path, issues);
        if (minimumLength is < 0 || maximumLength is < 1 || maximumLength is > 10_000 ||
            minimumLength.HasValue && maximumLength.HasValue && minimumLength > maximumLength)
            issues.Add(new("FieldValidationLengthInvalid", path, "Length limits must form a valid range between 0 and 10,000."));
        if (validation.TryGetProperty("pattern", out var pattern))
        {
            if (pattern.ValueKind != JsonValueKind.String || pattern.GetString()!.Length > 500)
                issues.Add(new("FieldValidationPatternInvalid", path + ".pattern", "Validation pattern must be a string no longer than 500 characters."));
            else
            {
                try { _ = new Regex(pattern.GetString()!, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)); }
                catch (ArgumentException) { issues.Add(new("FieldValidationPatternInvalid", path + ".pattern", "Validation pattern is not a valid regular expression.")); }
            }
        }
    }

    private static double? Number(JsonElement value, string property, string path, ICollection<FormSchemaValidationIssue> issues)
    {
        if (!value.TryGetProperty(property, out var item)) return null;
        if (item.ValueKind == JsonValueKind.Number && item.TryGetDouble(out var number) && double.IsFinite(number)) return number;
        issues.Add(new("FieldValidationNumberInvalid", path + "." + property, $"{property} must be a finite number."));
        return null;
    }

    private static int? Integer(JsonElement value, string property, string path, ICollection<FormSchemaValidationIssue> issues)
    {
        if (!value.TryGetProperty(property, out var item)) return null;
        if (item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out var number)) return number;
        issues.Add(new("FieldValidationIntegerInvalid", path + "." + property, $"{property} must be a whole number."));
        return null;
    }

    private static void ValidateOptions(JsonElement element, string path, ICollection<FormSchemaValidationIssue> issues)
    {
        if (!element.TryGetProperty("options", out var options) || options.ValueKind != JsonValueKind.Array || options.GetArrayLength() < 2)
        { issues.Add(new("ChoiceOptionsRequired", path + ".options", "Choice fields require at least two options.")); return; }
        var values = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var index = 0;
        foreach (var option in options.EnumerateArray())
        {
            var value = option.ValueKind == JsonValueKind.Object ? Text(option, "value") : null;
            var label = option.ValueKind == JsonValueKind.Object ? Text(option, "label") : null;
            if (string.IsNullOrWhiteSpace(value) || string.IsNullOrWhiteSpace(label))
                issues.Add(new("ChoiceOptionInvalid", $"{path}.options[{index}]", "Each option requires a value and label."));
            else if (!values.Add(value)) issues.Add(new("ChoiceOptionDuplicate", $"{path}.options[{index}].value", "Choice option values must be unique."));
            index++;
        }
    }

    private static void ValidateRules(JsonElement definition, ISet<string> keys, ISet<string> inputKeys,
        IReadOnlyDictionary<string, string> paths, ICollection<FormSchemaValidationIssue> issues)
    {
        if (!definition.TryGetProperty("rules", out var rules) || rules.ValueKind != JsonValueKind.Array)
        { issues.Add(new("RulesArrayRequired", "$.rules", "Rules must be an array.")); return; }
        var ruleIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var index = 0;
        foreach (var rule in rules.EnumerateArray())
        {
            var path = $"$.rules[{index}]";
            if (rule.ValueKind != JsonValueKind.Object) { issues.Add(new("RuleObjectRequired", path, "Each rule must be an object.")); index++; continue; }
            ValidateKey(rule, "ruleId", path + ".ruleId", ruleIds, issues);
            var target = Text(rule, "targetElementKey");
            if (target is null || !keys.Contains(target)) issues.Add(new("RuleTargetUnknown", path + ".targetElementKey", "Rule target must reference an existing element."));
            var effect = Text(rule, "effect");
            if (effect is null || !RuleEffects.Contains(effect)) issues.Add(new("RuleEffectUnsupported", path + ".effect", "Rule effect is not supported."));
            var combinator = Text(rule, "combinator");
            if (combinator is not ("And" or "Or")) issues.Add(new("RuleCombinatorInvalid", path + ".combinator", "Rule combinator must be And or Or."));
            if (!rule.TryGetProperty("conditions", out var conditions) || conditions.ValueKind != JsonValueKind.Array || conditions.GetArrayLength() == 0)
                issues.Add(new("RuleConditionRequired", path + ".conditions", "A rule requires at least one condition."));
            else
            {
                var conditionIndex = 0;
                foreach (var condition in conditions.EnumerateArray())
                {
                    var conditionPath = $"{path}.conditions[{conditionIndex}]";
                    var source = condition.ValueKind == JsonValueKind.Object ? Text(condition, "sourceElementKey") : null;
                    if (source is null || !inputKeys.Contains(source)) issues.Add(new("RuleSourceInvalid", conditionPath + ".sourceElementKey", "Rule source must reference an input field."));
                    if (source is not null && string.Equals(source, target, StringComparison.OrdinalIgnoreCase)) issues.Add(new("RuleSelfReference", conditionPath, "A field cannot control itself."));
                    var op = condition.ValueKind == JsonValueKind.Object ? Text(condition, "operator") : null;
                    if (op is null || !RuleOperators.Contains(op)) issues.Add(new("RuleOperatorUnsupported", conditionPath + ".operator", "Rule operator is not supported."));
                    conditionIndex++;
                }
            }
            if (target is not null && effect == "Hide" && paths.TryGetValue(target, out var targetPath))
                issues.Add(new("HiddenRequiredReview", targetPath, "Confirm that a hidden field is not required when this rule applies.", FormSchemaIssueSeverity.Warning));
            index++;
        }
    }

    private static void ValidatePdfLayout(JsonElement definition, ISet<string> inputKeys,
        ICollection<FormSchemaValidationIssue> issues)
    {
        if (!definition.TryGetProperty("pdfLayout", out var layout) || layout.ValueKind == JsonValueKind.Null) return;
        if (layout.ValueKind != JsonValueKind.Object)
        {
            issues.Add(new("PdfLayoutInvalid", "$.pdfLayout", "PDF layout must be an object or null."));
            return;
        }
        var status = Text(layout, "status");
        if (status is not ("AwaitingTemplate" or "Ready" or "NeedsReview"))
            issues.Add(new("PdfLayoutStatusInvalid", "$.pdfLayout.status", "PDF layout status is not supported."));
        var pageCount = 0;
        if (layout.TryGetProperty("template", out var template) && template.ValueKind == JsonValueKind.Object)
        {
            if (!template.TryGetProperty("pageCount", out var pages) || !pages.TryGetInt32(out pageCount) || pageCount is < 1 or > 500)
                issues.Add(new("PdfTemplatePageCountInvalid", "$.pdfLayout.template.pageCount", "PDF template page count must be between 1 and 500."));
            var sha = Text(template, "sha256");
            if (sha is null || sha.Length != 64 || !sha.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f'))
                issues.Add(new("PdfTemplateHashInvalid", "$.pdfLayout.template.sha256", "PDF template SHA-256 is invalid."));
        }
        else if (status is "Ready" or "NeedsReview")
            issues.Add(new("PdfTemplateMetadataRequired", "$.pdfLayout.template", "A configured PDF layout requires template metadata."));
        if (!layout.TryGetProperty("placements", out var placements)) return;
        if (placements.ValueKind != JsonValueKind.Array || placements.GetArrayLength() > 200)
        {
            issues.Add(new("PdfPlacementsInvalid", "$.pdfLayout.placements", "PDF placements must be an array with at most 200 entries."));
            return;
        }
        var placementKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var index = 0;
        foreach (var placement in placements.EnumerateArray())
        {
            var path = $"$.pdfLayout.placements[{index}]";
            if (placement.ValueKind != JsonValueKind.Object) { issues.Add(new("PdfPlacementInvalid", path, "Each PDF placement must be an object.")); index++; continue; }
            ValidateKey(placement, "placementKey", path + ".placementKey", placementKeys, issues);
            var elementKey = Text(placement, "elementKey");
            if (elementKey is null || !inputKeys.Contains(elementKey)) issues.Add(new("PdfPlacementElementInvalid", path + ".elementKey", "PDF placement must reference an input field."));
            if (!placement.TryGetProperty("pageNumber", out var page) || !page.TryGetInt32(out var pageNumber) || pageNumber < 1)
                issues.Add(new("PdfPlacementPageInvalid", path + ".pageNumber", "PDF placement page is invalid."));
            else if (pageCount > 0 && pageNumber > pageCount)
                issues.Add(new("PdfPlacementPageMissing", path + ".pageNumber", "PDF placement references a page missing from the replacement template.",
                    status == "NeedsReview" ? FormSchemaIssueSeverity.Warning : FormSchemaIssueSeverity.Error));
            if (!placement.TryGetProperty("bounds", out var bounds) || bounds.ValueKind != JsonValueKind.Object)
                issues.Add(new("PdfPlacementBoundsInvalid", path + ".bounds", "PDF placement requires normalized bounds."));
            else
            {
                var x = Fraction(bounds, "x", path, issues); var y = Fraction(bounds, "y", path, issues);
                var width = Fraction(bounds, "width", path, issues); var height = Fraction(bounds, "height", path, issues);
                if (width <= 0 || height <= 0 || x + width > 1.000001 || y + height > 1.000001)
                    issues.Add(new("PdfPlacementBoundsInvalid", path + ".bounds", "PDF placement bounds must fit inside the page."));
            }
            index++;
        }
    }

    private static double Fraction(JsonElement value, string property, string path,
        ICollection<FormSchemaValidationIssue> issues)
    {
        if (value.TryGetProperty(property, out var item) && item.TryGetDouble(out var number) && double.IsFinite(number) && number >= 0 && number <= 1) return number;
        issues.Add(new("PdfPlacementCoordinateInvalid", path + ".bounds." + property, $"{property} must be between 0 and 1."));
        return 0;
    }

    private static string? ValidateKey(JsonElement value, string property, string path, ISet<string> keys, ICollection<FormSchemaValidationIssue> issues)
    {
        var key = Text(value, property);
        if (string.IsNullOrWhiteSpace(key) || key.Length > 80 || !KeyPattern().IsMatch(key))
            issues.Add(new("StableKeyInvalid", path, "Keys must start with a letter and contain only letters, numbers, and underscores."));
        else if (!keys.Add(key)) issues.Add(new("StableKeyDuplicate", path, $"Key '{key}' is already used."));
        return string.IsNullOrWhiteSpace(key) ? null : key;
    }

    private static void RequiredText(JsonElement value, string property, string path, int maximum, ICollection<FormSchemaValidationIssue> issues)
    {
        var text = Text(value, property);
        if (string.IsNullOrWhiteSpace(text)) issues.Add(new("TextRequired", path, $"{property} is required."));
        else if (text.Length > maximum) issues.Add(new("TextTooLong", path, $"{property} cannot exceed {maximum} characters."));
    }

    private static string? Text(JsonElement value, string property) =>
        value.TryGetProperty(property, out var item) && item.ValueKind == JsonValueKind.String ? item.GetString() : null;

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_]*$", RegexOptions.CultureInvariant)]
    private static partial Regex KeyPattern();
}
