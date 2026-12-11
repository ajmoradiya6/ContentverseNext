using System.Text.Json;
using System.Text.RegularExpressions;

namespace Contentverse.Modules.Configuration;

public enum WorkflowIntegrationCredentialMode
{
    None,
    Bearer,
    ApiKey,
    HmacSha256
}

public enum WorkflowIntegrationDeliveryMode
{
    Synchronous,
    Callback
}

public sealed record WorkflowIntegrationOperation(
    string OperationKey,
    string Method,
    string RelativePath,
    WorkflowIntegrationCredentialMode CredentialMode,
    string? CredentialJsonProperty,
    string? ApiKeyHeaderName,
    string? SignatureHeaderName,
    string? TimestampHeaderName,
    IReadOnlyDictionary<string, string> Headers,
    bool RequireJsonResponse,
    WorkflowIntegrationDeliveryMode DeliveryMode,
    TimeSpan CallbackTimeout);

public enum WorkflowIntegrationResponseBindingKind
{
    Direct,
    Reduction
}

public sealed record WorkflowIntegrationResponseFieldBinding(
    string TargetFieldKey,
    WorkflowIntegrationResponseBindingKind BindingKind,
    string SourcePath,
    string? ValuePath,
    string? ReductionOperator,
    string? EmptyValueJson);

/// <summary>
/// Validates and reads the provider-neutral operations that Workflow definitions may invoke.
/// Credentials never belong in this structure; they are resolved from the connection's managed
/// secret reference by the integration worker.
/// </summary>
public static partial class WorkflowIntegrationOperationSettings
{
    private static readonly HashSet<string> Methods = new(StringComparer.OrdinalIgnoreCase)
        { "GET", "POST", "PUT", "PATCH", "DELETE" };
    private static readonly HashSet<string> ForbiddenHeaders = new(StringComparer.OrdinalIgnoreCase)
        { "Authorization", "Cookie", "Host", "Content-Length", "Transfer-Encoding", "Proxy-Authorization" };

    public static IReadOnlyList<string> Validate(
        JsonElement settings,
        IntegrationAuthenticationMode authenticationMode,
        bool active,
        bool hasEndpoint)
    {
        var errors = new List<string>();
        if (settings.ValueKind != JsonValueKind.Object
            || !settings.TryGetProperty("workflowOperations", out var configured))
            return errors;
        if (configured.ValueKind != JsonValueKind.Object)
        {
            errors.Add("Workflow operations must be a JSON object keyed by operation name.");
            return errors;
        }
        var operations = configured.EnumerateObject().Take(51).ToArray();
        if (operations.Length > 50)
            errors.Add("A connection can expose at most 50 Workflow operations.");
        if (active && operations.Length > 0 && !hasEndpoint)
            errors.Add("An active connection with Workflow operations requires an HTTPS endpoint URL.");
        foreach (var property in operations.Take(50))
        {
            if (!OperationKeyPattern().IsMatch(property.Name))
            {
                errors.Add("Workflow operation keys must use 1-100 letters, numbers, dots, dashes, or underscores.");
                continue;
            }
            errors.AddRange(Parse(property.Name, property.Value, authenticationMode, out _));
        }
        return errors;
    }

    public static IReadOnlyList<string> Find(
        JsonElement settings,
        string operationKey,
        IntegrationAuthenticationMode authenticationMode,
        out WorkflowIntegrationOperation? operation)
    {
        operation = null;
        if (settings.ValueKind != JsonValueKind.Object
            || !settings.TryGetProperty("workflowOperations", out var configured)
            || configured.ValueKind != JsonValueKind.Object
            || !configured.TryGetProperty(operationKey, out var value))
            return ["The Workflow operation is not allowlisted by this connection."];
        return Parse(operationKey, value, authenticationMode, out operation);
    }

    public static IReadOnlySet<string> ResponseDocumentFieldTargets(
        JsonElement settings,
        string operationKey) => ResponseDocumentFieldBindings(settings, operationKey)
        .Select(value => value.TargetFieldKey).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public static bool AllowsSensitiveDocumentFieldMappings(
        JsonElement settings,
        string operationKey) => settings.ValueKind == JsonValueKind.Object
        && settings.TryGetProperty("workflowOperations", out var configured)
        && configured.ValueKind == JsonValueKind.Object
        && configured.TryGetProperty(operationKey, out var operation)
        && operation.ValueKind == JsonValueKind.Object
        && operation.TryGetProperty("allowSensitiveFieldMappings", out var allowed)
        && allowed.ValueKind == JsonValueKind.True;

    public static IReadOnlyList<WorkflowIntegrationResponseFieldBinding> ResponseDocumentFieldBindings(
        JsonElement settings,
        string operationKey)
    {
        var bindings = new List<WorkflowIntegrationResponseFieldBinding>();
        if (settings.ValueKind != JsonValueKind.Object
            || !settings.TryGetProperty("workflowOperations", out var configured)
            || configured.ValueKind != JsonValueKind.Object
            || !configured.TryGetProperty(operationKey, out var operation)
            || operation.ValueKind != JsonValueKind.Object)
            return bindings;
        if (operation.TryGetProperty("responseFieldMappings", out var mappings)
            && mappings.ValueKind == JsonValueKind.Object)
            foreach (var mapping in mappings.EnumerateObject().Take(50))
                if (mapping.Value.ValueKind == JsonValueKind.String
                    && FieldKeyPattern().IsMatch(mapping.Value.GetString() ?? string.Empty))
                    bindings.Add(new(mapping.Value.GetString()!,
                        WorkflowIntegrationResponseBindingKind.Direct, mapping.Name,
                        null, null, null));
        if (operation.TryGetProperty("responseFieldReductions", out var reductions)
            && reductions.ValueKind == JsonValueKind.Array)
            foreach (var reduction in reductions.EnumerateArray().Take(20))
                if (reduction.ValueKind == JsonValueKind.Object
                    && Text(reduction, "targetFieldKey") is { } target
                    && FieldKeyPattern().IsMatch(target)
                    && Text(reduction, "arrayPath") is { } arrayPath
                    && Text(reduction, "operator") is { } reductionOperator)
                    bindings.Add(new(target,
                        WorkflowIntegrationResponseBindingKind.Reduction, arrayPath,
                        Text(reduction, "valuePath"), reductionOperator,
                        reduction.TryGetProperty("emptyValue", out var emptyValue)
                            ? CanonicalScalarJson(emptyValue) : null));
        return bindings;
    }

    private static IReadOnlyList<string> Parse(
        string operationKey,
        JsonElement value,
        IntegrationAuthenticationMode authenticationMode,
        out WorkflowIntegrationOperation? operation)
    {
        operation = null;
        var errors = new List<string>();
        if (value.ValueKind != JsonValueKind.Object)
            return [$"Workflow operation '{operationKey}' must be a JSON object."];

        var method = Text(value, "method")?.ToUpperInvariant();
        if (value.TryGetProperty("repeatSafety", out var repeatSafety)
            && (repeatSafety.ValueKind != JsonValueKind.String || repeatSafety.GetString() != "ReadOnly"
                || method != "GET" || (Text(value,"deliveryMode") ?? "Synchronous") != "Synchronous"))
            errors.Add($"Workflow operation '{operationKey}' may declare ReadOnly repeat safety only for synchronous GET operations. The administrator must verify that it has no external side effects.");
        var path = Text(value, "path");
        if (method is null || !Methods.Contains(method))
            errors.Add($"Workflow operation '{operationKey}' has an unsupported HTTP method.");
        if (!IsSafeRelativePath(path))
            errors.Add($"Workflow operation '{operationKey}' must use a root-relative path without a query or fragment.");

        var credentialText = Text(value, "credentialMode") ?? "None";
        if (!Enum.TryParse<WorkflowIntegrationCredentialMode>(credentialText, true, out var credentialMode))
        {
            errors.Add($"Workflow operation '{operationKey}' has an unsupported credential mode.");
            credentialMode = WorkflowIntegrationCredentialMode.None;
        }
        if (!CredentialModeMatches(authenticationMode, credentialMode))
            errors.Add($"Workflow operation '{operationKey}' credential mode does not match the connection authentication mode.");

        var credentialProperty = Text(value, "credentialJsonProperty");
        if (credentialProperty is not null && !JsonPropertyPattern().IsMatch(credentialProperty))
            errors.Add($"Workflow operation '{operationKey}' has an invalid managed-credential property name.");
        var apiKeyHeader = Text(value, "apiKeyHeaderName");
        var signatureHeader = Text(value, "signatureHeaderName") ?? "X-Contentverse-Signature";
        var timestampHeader = Text(value, "timestampHeaderName") ?? "X-Contentverse-Timestamp";
        if (credentialMode == WorkflowIntegrationCredentialMode.ApiKey && !IsSafeHeader(apiKeyHeader))
            errors.Add($"Workflow operation '{operationKey}' requires a safe API-key header name.");
        if (credentialMode == WorkflowIntegrationCredentialMode.HmacSha256
            && (!IsSafeHeader(signatureHeader) || !IsSafeHeader(timestampHeader)))
            errors.Add($"Workflow operation '{operationKey}' requires safe signature and timestamp header names.");

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (value.TryGetProperty("headers", out var configuredHeaders))
        {
            if (configuredHeaders.ValueKind != JsonValueKind.Object)
                errors.Add($"Workflow operation '{operationKey}' headers must be a JSON object.");
            else
            {
                var values = configuredHeaders.EnumerateObject().Take(21).ToArray();
                if (values.Length > 20)
                    errors.Add($"Workflow operation '{operationKey}' can define at most 20 static headers.");
                foreach (var header in values.Take(20))
                {
                    var headerValue = header.Value.ValueKind == JsonValueKind.String
                        ? header.Value.GetString() : null;
                    if (!IsSafeHeader(header.Name) || headerValue is null
                        || headerValue.Length > 512 || headerValue.Contains('\r') || headerValue.Contains('\n'))
                        errors.Add($"Workflow operation '{operationKey}' contains an invalid static header.");
                    else headers[header.Name] = headerValue;
                }
            }
        }
        if (credentialMode == WorkflowIntegrationCredentialMode.ApiKey
            && apiKeyHeader is not null && headers.ContainsKey(apiKeyHeader))
            errors.Add($"Workflow operation '{operationKey}' cannot override its managed API-key header with a static value.");
        if (credentialMode == WorkflowIntegrationCredentialMode.HmacSha256)
        {
            if (string.Equals(signatureHeader, timestampHeader, StringComparison.OrdinalIgnoreCase))
                errors.Add($"Workflow operation '{operationKey}' signature and timestamp headers must be distinct.");
            if (headers.ContainsKey(signatureHeader) || headers.ContainsKey(timestampHeader))
                errors.Add($"Workflow operation '{operationKey}' cannot override managed HMAC headers with static values.");
        }

        ValidateFieldMappings(operationKey, value, errors);
        ValidateFieldReductions(operationKey, value, errors);
        ValidateParticipantMappings(operationKey, value, errors);
        var requireJson = !value.TryGetProperty("requireJsonResponse", out var require)
            || require.ValueKind != JsonValueKind.False;
        if (!requireJson && HasResponseMappings(value))
            errors.Add($"Workflow operation '{operationKey}' response mappings require a JSON response.");
        var deliveryText = Text(value, "deliveryMode") ?? "Synchronous";
        if (!Enum.TryParse<WorkflowIntegrationDeliveryMode>(deliveryText, true, out var deliveryMode))
        {
            errors.Add($"Workflow operation '{operationKey}' has an unsupported delivery mode.");
            deliveryMode = WorkflowIntegrationDeliveryMode.Synchronous;
        }
        var callbackTimeoutMinutes = 60;
        if (value.TryGetProperty("callbackTimeoutMinutes", out var callbackTimeout)
            && (callbackTimeout.ValueKind != JsonValueKind.Number
                || !callbackTimeout.TryGetInt32(out callbackTimeoutMinutes)
                || callbackTimeoutMinutes is < 1 or > 10_080))
            errors.Add($"Workflow operation '{operationKey}' callback timeout must be between 1 and 10,080 minutes.");
        if (errors.Count == 0)
            operation = new(operationKey, method!, path!, credentialMode,
                credentialProperty, apiKeyHeader, signatureHeader, timestampHeader,
                headers, requireJson, deliveryMode, TimeSpan.FromMinutes(callbackTimeoutMinutes));
        return errors;
    }

    private static void ValidateFieldMappings(string operationKey, JsonElement value, List<string> errors)
    {
        if (value.TryGetProperty("allowSensitiveFieldMappings", out var allowSensitive)
            && allowSensitive.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            errors.Add($"Workflow operation '{operationKey}' sensitive-field mapping flag must be boolean.");
        if (!value.TryGetProperty("responseFieldMappings", out var mappings)) return;
        if (mappings.ValueKind != JsonValueKind.Object)
        {
            errors.Add($"Workflow operation '{operationKey}' field mappings must be a JSON object.");
            return;
        }
        var values = mappings.EnumerateObject().Take(51).ToArray();
        if (values.Length > 50)
            errors.Add($"Workflow operation '{operationKey}' can map at most 50 Document fields.");
        foreach (var mapping in values.Take(50))
            if (!IsValidResponsePath(mapping.Name)
                || mapping.Value.ValueKind != JsonValueKind.String
                || !FieldKeyPattern().IsMatch(mapping.Value.GetString() ?? string.Empty))
                errors.Add($"Workflow operation '{operationKey}' contains an invalid Document field mapping.");
    }

    private static void ValidateParticipantMappings(string operationKey, JsonElement value, List<string> errors)
    {
        if (!value.TryGetProperty("responseParticipantMappings", out var mappings)) return;
        if (mappings.ValueKind != JsonValueKind.Object)
        {
            errors.Add($"Workflow operation '{operationKey}' participant mappings must be a JSON object.");
            return;
        }
        var roles = mappings.EnumerateObject().Take(21).ToArray();
        if (roles.Length > 20)
            errors.Add($"Workflow operation '{operationKey}' can map at most 20 participant roles.");
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "displayName", "organizationName", "languageCode", "timeZoneId" };
        foreach (var role in roles.Take(20))
        {
            if (!RoleCodePattern().IsMatch(role.Name) || role.Value.ValueKind != JsonValueKind.Object)
            {
                errors.Add($"Workflow operation '{operationKey}' contains an invalid participant role mapping.");
                continue;
            }
            var attributes = role.Value.EnumerateObject().Take(11).ToArray();
            if (attributes.Length is 0 or > 10)
                errors.Add($"Workflow operation '{operationKey}' participant mappings require 1-10 attributes per role.");
            foreach (var attribute in attributes.Take(10))
                if (!allowed.Contains(attribute.Name)
                    || attribute.Value.ValueKind != JsonValueKind.String
                    || !IsValidResponsePath(attribute.Value.GetString()))
                    errors.Add($"Workflow operation '{operationKey}' contains an invalid participant attribute mapping.");
        }
    }

    private static void ValidateFieldReductions(
        string operationKey, JsonElement value, List<string> errors)
    {
        if (!value.TryGetProperty("responseFieldReductions", out var reductions)) return;
        if (reductions.ValueKind != JsonValueKind.Array)
        {
            errors.Add($"Workflow operation '{operationKey}' field reductions must be a JSON array.");
            return;
        }
        var values = reductions.EnumerateArray().Take(21).ToArray();
        if (values.Length is 0 or > 20)
            errors.Add($"Workflow operation '{operationKey}' can define 1-20 field reductions.");
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var reduction in values.Take(20))
        {
            if (reduction.ValueKind != JsonValueKind.Object)
            {
                errors.Add($"Workflow operation '{operationKey}' contains an invalid field reduction.");
                continue;
            }
            var arrayPath = Text(reduction, "arrayPath");
            var valuePath = Text(reduction, "valuePath");
            var target = Text(reduction, "targetFieldKey");
            var operation = Text(reduction, "operator");
            var hasEmptyValue = reduction.TryGetProperty("emptyValue", out var emptyValue);
            var validOperator = operation is "Maximum" or "Minimum" or "Sum"
                or "Count" or "Any" or "All" or "SingleOrDefault" or "SingleDistinct";
            if (!IsValidResponsePath(arrayPath)
                || operation != "Count" && !IsValidResponsePath(valuePath)
                || !validOperator || target is null || !FieldKeyPattern().IsMatch(target)
                || (operation is "SingleOrDefault" or "SingleDistinct") && !hasEmptyValue
                || hasEmptyValue && !IsValidReductionEmptyValue(operation, emptyValue)
                || !targets.Add(target))
                errors.Add($"Workflow operation '{operationKey}' contains an invalid field reduction.");
        }
        if (value.TryGetProperty("responseFieldMappings", out var mappings)
            && mappings.ValueKind == JsonValueKind.Object)
            foreach (var mapping in mappings.EnumerateObject().Take(50))
                if (mapping.Value.ValueKind == JsonValueKind.String
                    && targets.Contains(mapping.Value.GetString() ?? string.Empty))
                    errors.Add($"Workflow operation '{operationKey}' maps a Document field more than once.");
    }

    private static bool HasResponseMappings(JsonElement value) =>
        value.TryGetProperty("responseFieldMappings", out var fields)
            && fields.ValueKind == JsonValueKind.Object && fields.EnumerateObject().Any()
        || value.TryGetProperty("responseFieldReductions", out var reductions)
            && reductions.ValueKind == JsonValueKind.Array && reductions.EnumerateArray().Any()
        || value.TryGetProperty("responseParticipantMappings", out var participants)
            && participants.ValueKind == JsonValueKind.Object && participants.EnumerateObject().Any();

    private static bool CredentialModeMatches(
        IntegrationAuthenticationMode authenticationMode,
        WorkflowIntegrationCredentialMode credentialMode) => authenticationMode switch
        {
            IntegrationAuthenticationMode.None => credentialMode == WorkflowIntegrationCredentialMode.None,
            IntegrationAuthenticationMode.ApiKey => credentialMode == WorkflowIntegrationCredentialMode.ApiKey,
            IntegrationAuthenticationMode.WebhookSecret => credentialMode == WorkflowIntegrationCredentialMode.HmacSha256,
            IntegrationAuthenticationMode.OAuth2 or IntegrationAuthenticationMode.ServiceAccount =>
                credentialMode == WorkflowIntegrationCredentialMode.Bearer,
            _ => false
        };

    private static string? Text(JsonElement value, string property) =>
        value.TryGetProperty(property, out var found) && found.ValueKind == JsonValueKind.String
            ? found.GetString()?.Trim() : null;

    private static string CanonicalScalarJson(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Number when value.TryGetDecimal(out var number) =>
            number.ToString(System.Globalization.CultureInfo.InvariantCulture),
        JsonValueKind.String => JsonSerializer.Serialize(value.GetString()),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Null => "null",
        _ => value.GetRawText()
    };

    public static bool IsValidResponsePath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 500) return false;
        if (value[0] != '/') return JsonPropertyPattern().IsMatch(value);
        var segments = value.Split('/');
        if (segments.Length is < 2 or > 17) return false;
        return segments.Skip(1).All(segment => TryDecodePointerSegment(segment, out _));
    }

    public static bool TryResolveResponsePath(
        JsonElement root, string path, out JsonElement value)
    {
        value = root;
        if (!IsValidResponsePath(path)) return false;
        if (path[0] != '/') return root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty(path, out value);
        foreach (var encodedSegment in path.Split('/').Skip(1))
        {
            if (!TryDecodePointerSegment(encodedSegment, out var segment)) return false;
            if (value.ValueKind == JsonValueKind.Object)
            {
                if (!value.TryGetProperty(segment, out value)) return false;
                continue;
            }
            if (value.ValueKind != JsonValueKind.Array
                || !int.TryParse(segment, System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var index)
                || index < 0 || index > 1_000
                || segment.Length > 1 && segment[0] == '0'
                || index >= value.GetArrayLength()) return false;
            value = value[index];
        }
        return true;
    }

    public static bool IsValidReductionEmptyValue(string? operation, JsonElement value) =>
        operation switch
        {
            "Maximum" or "Minimum" or "Sum" =>
                value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out _),
            "Any" or "All" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
            "SingleOrDefault" or "SingleDistinct" => value.ValueKind switch
            {
                JsonValueKind.String => value.GetString()?.Length <= 1_000,
                JsonValueKind.Number => value.GetRawText().Length <= 128,
                JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null => true,
                _ => false
            },
            _ => false
        };

    private static bool TryDecodePointerSegment(string encoded, out string decoded)
    {
        decoded = string.Empty;
        if (encoded.Length is < 1 or > 240) return false;
        var builder = new System.Text.StringBuilder(encoded.Length);
        for (var index = 0; index < encoded.Length; index++)
        {
            if (encoded[index] != '~')
            {
                builder.Append(encoded[index]);
                continue;
            }
            if (++index >= encoded.Length || encoded[index] is not ('0' or '1')) return false;
            builder.Append(encoded[index] == '0' ? '~' : '/');
        }
        decoded = builder.ToString();
        return decoded.Length is > 0 and <= 200;
    }
    private static bool IsSafeRelativePath(string? value) => value is not null
        && value.Length is > 0 and <= 1_000 && value[0] == '/'
        && !value.StartsWith("//", StringComparison.Ordinal) && !value.Contains('\\')
        && !value.Contains('?') && !value.Contains('#')
        && !value.Split('/', StringSplitOptions.RemoveEmptyEntries).Any(segment => segment is "." or "..");
    private static bool IsSafeHeader(string? value) => value is not null
        && HeaderPattern().IsMatch(value) && !ForbiddenHeaders.Contains(value);

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,99}$", RegexOptions.CultureInvariant)]
    private static partial Regex OperationKeyPattern();
    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_.-]{0,119}$", RegexOptions.CultureInvariant)]
    private static partial Regex JsonPropertyPattern();
    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_.-]{0,119}$", RegexOptions.CultureInvariant)]
    private static partial Regex FieldKeyPattern();
    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,79}$", RegexOptions.CultureInvariant)]
    private static partial Regex RoleCodePattern();
    [GeneratedRegex("^[!#$%&'*+.^_`|~0-9A-Za-z-]{1,100}$", RegexOptions.CultureInvariant)]
    private static partial Regex HeaderPattern();
}
