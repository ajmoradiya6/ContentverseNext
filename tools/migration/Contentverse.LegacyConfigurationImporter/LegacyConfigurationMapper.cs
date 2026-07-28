using System.Text.Json;
using Contentverse.Modules.Configuration;

namespace Contentverse.LegacyConfigurationImporter;

public enum MappingStatus { Mapped, SecretReferenceRequired, Unknown, Invalid, ScopeNotAllowed }

public sealed record LegacyMappingResult(
    string LegacyKey,
    string? SettingKey,
    MappingStatus Status,
    JsonElement? Value,
    string Message);

public static class LegacyConfigurationMapper
{
    private static readonly IReadOnlyDictionary<string, Mapping> Mappings = BuildMappings();

    public static LegacyMappingResult Map(string key, string value, ConfigurationScope scope)
    {
        if (IsSensitive(key))
            return new(key, null, MappingStatus.SecretReferenceRequired, null,
                "Credential value was excluded; create a secret reference.");
        if (!Mappings.TryGetValue(key, out var mapping))
            return new(key, null, MappingStatus.Unknown, null, "No approved migration mapping exists.");
        if (!mapping.Scopes.Contains(scope))
            return new(key, mapping.SettingKey, MappingStatus.ScopeNotAllowed, null,
                $"Setting cannot be imported at {scope} scope.");

        try
        {
            return new(key, mapping.SettingKey, MappingStatus.Mapped, mapping.Convert(value), "Ready to import.");
        }
        catch (ArgumentException exception)
        {
            return new(key, mapping.SettingKey, MappingStatus.Invalid, null, exception.Message);
        }
    }

    private static IReadOnlyDictionary<string, Mapping> BuildMappings()
    {
        var all = Scopes(ConfigurationScope.Deployment, ConfigurationScope.Tenant, ConfigurationScope.Room);
        var deployment = Scopes(ConfigurationScope.Deployment);
        var deploymentTenant = Scopes(ConfigurationScope.Deployment, ConfigurationScope.Tenant);
        return new Dictionary<string, Mapping>(StringComparer.OrdinalIgnoreCase)
        {
            ["downloadfiletype"] = new("documents.download-format", all, DownloadFormat),
            ["codepage"] = new("ocr.code-page", all, Text),
            ["language"] = new("ocr.default-language", all, Text),
            ["AutoLaunch"] = new("viewer.office.editing-enabled", all, Boolean),
            ["retainOrientation"] = new("pdf.retain-orientation", all, Boolean),
            ["Orientation"] = new("pdf.retain-orientation", all, Boolean),
            ["retainColor"] = new("pdf.retain-color", all, Boolean),
            ["pdfQuality"] = new("pdf.quality", all, Quality),
            ["signatureTimeStamp"] = new("signature.timestamp-enabled", all, Boolean),
            ["enableDragAndDropOnNodeAndRecord"] = new("documents.drag-drop-enabled", all, Boolean),
            ["showOnlyDateTimeSignature"] = new("signature.display-date-only", all, Boolean),
            ["enableCaptcha"] = new("security.captcha-enabled", deploymentTenant, Boolean),
            ["BurnSignatureOnSave"] = new("signature.burn-on-save", all, Boolean),
            ["pdfdepth"] = new("pdf.color-depth", all, FirstInteger),
            ["ConvertToPDFOptions"] = new("documents.convert-to-pdf-mode", all, Text),
            ["PDFViewingOption"] = new("viewer.pdf-mode", all, ViewerMode),
            ["OfficeViewingOption"] = new("viewer.office-mode", all, ViewerMode),
            ["BucketName"] = new("storage.s3.bucket", deployment, Text),
            ["S3Region"] = new("storage.s3.region", deployment, Text),
            ["QFactor"] = new("pdf.jpeg-quality-factor", all, FirstInteger),
            ["wopiDomainName"] = new("integrations.wopi.base-url", deploymentTenant, Text),
            ["maxpdfcacheID"] = new("pdf.cache.maximum-documents", deploymentTenant, FirstInteger),
            ["pdfnotificationmailid"] = new("notifications.pdf.failure-recipient", deploymentTenant, Text),
            ["sortNavigationTreeId"] = new("documents.navigation-sort", all, Text),
            ["RedactionWhiteOut"] = new("redaction.display-mode", all, RedactionMode),
            ["sessionTimeOut"] = new("security.session-timeout-minutes", deploymentTenant, FirstInteger),
            ["dockerPdfUrl"] = new("services.pdf.base-url", deployment, Text),
            ["dockerWordUrl"] = new("services.office.word-base-url", deployment, Text),
            ["dockerExcelUrl"] = new("services.office.excel-base-url", deployment, Text),
            ["dockerPythonUrl"] = new("services.pdf-utility.base-url", deployment, Text),
            ["useDocNameWhileExportMail"] = new("documents.export-use-document-name", all, Boolean),
            ["QuickFindLoadMoreCount"] = new("search.quick-find-page-size", all, FirstInteger),
            ["promptAuthorizationSensitiveAction"] = new("security.sensitive-action-reauthentication", deploymentTenant, Boolean)
        };
    }

    private static bool IsSensitive(string key) =>
        key.Contains("password", StringComparison.OrdinalIgnoreCase) ||
        key.Contains("secret", StringComparison.OrdinalIgnoreCase) ||
        key.Contains("privatekey", StringComparison.OrdinalIgnoreCase) ||
        key.Equals("AccessKeyID", StringComparison.OrdinalIgnoreCase) ||
        key.Equals("AccessSecretKey", StringComparison.OrdinalIgnoreCase) ||
        key.Equals("clientSecret", StringComparison.OrdinalIgnoreCase);

    private static JsonElement Text(string value) => JsonSerializer.SerializeToElement(value.Trim());

    private static JsonElement Boolean(string value)
    {
        var normalized = value.Trim();
        if (normalized is "1" || normalized.Equals("true", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("yes", StringComparison.OrdinalIgnoreCase) || normalized.Equals("on", StringComparison.OrdinalIgnoreCase))
            return JsonSerializer.SerializeToElement(true);
        if (normalized is "0" || normalized.Equals("false", StringComparison.OrdinalIgnoreCase) ||
            normalized.Equals("no", StringComparison.OrdinalIgnoreCase) || normalized.Equals("off", StringComparison.OrdinalIgnoreCase))
            return JsonSerializer.SerializeToElement(false);
        throw new ArgumentException("Legacy value is not a recognized boolean.");
    }

    private static JsonElement FirstInteger(string value)
    {
        var digits = new string(value.Trim().TakeWhile(character => char.IsDigit(character) || character == '-').ToArray());
        if (!long.TryParse(digits, out var number)) throw new ArgumentException("Legacy value does not begin with an integer.");
        return JsonSerializer.SerializeToElement(number);
    }

    private static JsonElement Quality(string value) => value.Trim().ToLowerInvariant() switch
    {
        "high" => JsonSerializer.SerializeToElement(90),
        "medium" => JsonSerializer.SerializeToElement(75),
        "low" => JsonSerializer.SerializeToElement(50),
        _ => FirstInteger(value)
    };

    private static JsonElement DownloadFormat(string value)
    {
        if (value.Contains("pdf", StringComparison.OrdinalIgnoreCase)) return JsonSerializer.SerializeToElement("PDF");
        if (value.Contains("tif", StringComparison.OrdinalIgnoreCase)) return JsonSerializer.SerializeToElement("TIFF");
        return JsonSerializer.SerializeToElement("Original");
    }

    private static JsonElement ViewerMode(string value)
    {
        if (value.Contains("syncfusion", StringComparison.OrdinalIgnoreCase) || value.Contains("advance", StringComparison.OrdinalIgnoreCase))
            return JsonSerializer.SerializeToElement("Lightweight");
        if (value.Contains("lead", StringComparison.OrdinalIgnoreCase) || value.Contains("default", StringComparison.OrdinalIgnoreCase))
            return JsonSerializer.SerializeToElement("BroadFormat");
        if (value.Contains("auto", StringComparison.OrdinalIgnoreCase)) return JsonSerializer.SerializeToElement("Automatic");
        throw new ArgumentException("Legacy viewer value cannot be mapped to a provider-neutral mode.");
    }

    private static JsonElement RedactionMode(string value) =>
        JsonSerializer.SerializeToElement(value.Contains("white", StringComparison.OrdinalIgnoreCase) || value == "1" ? "Whiteout" : "Blackout");

    private static IReadOnlySet<ConfigurationScope> Scopes(params ConfigurationScope[] scopes) => scopes.ToHashSet();
    private sealed record Mapping(string SettingKey, IReadOnlySet<ConfigurationScope> Scopes, Func<string, JsonElement> Convert);
}
