using System.Security.Cryptography;
using System.Text.Json;

namespace Contentverse.Modules.Configuration;

public sealed record InsuranceConnectorAdapterManifest(
    Guid AdapterId, string AdapterCode, string AdapterVersion,
    string CustomerSystemProfile, IReadOnlyList<string> SupportedOperations)
{
    public string ConnectorSubject { get; init; } = "reference:connector";
    public long? ConnectionVersion { get; init; }
}

public sealed record InsuranceConnectorConformanceScenario(
    string OperationCode, bool SchemaValid, bool IdempotencyVerified,
    bool SensitiveOutputAbsent, bool Passed, string? FailureCode);

public sealed record InsuranceConnectorConformanceEvidence(
    Guid AdapterId, string AdapterCode, string AdapterVersion,
    string CustomerSystemProfile, string ConnectorSubject, long? ConnectionVersion,
    string ContractVersion, string ConformanceSuiteVersion,
    IReadOnlyList<string> PassedOperations,
    IReadOnlyList<InsuranceConnectorConformanceScenario> Scenarios,
    DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt);

public sealed record InsuranceConnectorConformanceAttestation(
    InsuranceConnectorConformanceEvidence Evidence,
    string EvidenceSha256,
    string Signature,
    string SigningKeyId);

public interface IInsuranceConnectorSandboxAdapter
{
    InsuranceConnectorAdapterManifest Manifest { get; }
    ValueTask<JsonElement> ExecuteAsync(
        string operationCode, JsonElement request, CancellationToken cancellationToken = default);
}

public interface IInsuranceConnectorEvidenceSigner
{
    bool IsConfigured { get; }
    string SigningKeyId { get; }
    InsuranceConnectorConformanceAttestation Sign(InsuranceConnectorConformanceEvidence evidence);
    bool Verify(InsuranceConnectorConformanceAttestation attestation);
}

public sealed class InsuranceConnectorConformanceRunner
{
    private static readonly JsonSerializerOptions ContractJson = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public async ValueTask<InsuranceConnectorConformanceEvidence> RunAsync(
        IInsuranceConnectorSandboxAdapter adapter, DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var manifest = adapter.Manifest;
        var manifestErrors = InsuranceConnectorCertificationValidator.Validate(
            new SaveInsuranceConnectorAdapterCommand(manifest.AdapterId, "sandbox",
                Guid.Parse("11111111-1111-1111-1111-111111111111"), manifest.AdapterCode,
                manifest.AdapterVersion, manifest.CustomerSystemProfile,
                "reference:connector",
                manifest.SupportedOperations, null, "conformance-runner"));
        if (manifestErrors.Count > 0)
            throw new ArgumentException(manifestErrors[0], nameof(adapter));

        var scenarios = new List<InsuranceConnectorConformanceScenario>();
        foreach (var operation in manifest.SupportedOperations.OrderBy(value => value, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var request = RequestFor(operation, manifest.AdapterId);
                var first = await adapter.ExecuteAsync(operation, request, cancellationToken);
                JsonElement? replay = null;
                if (InsuranceConnectorContract.Operations.Single(value =>
                        value.OperationCode == operation).RequiresIdempotencyKey)
                    replay = await adapter.ExecuteAsync(operation, request, cancellationToken);
                scenarios.Add(EvaluateOperation(operation, first, replay));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                scenarios.Add(new(operation, false, false, false, false,
                    "AdapterExecutionFailed"));
            }
        }
        var passedOperations = scenarios.Where(value => value.Passed)
            .Select(value => value.OperationCode).OrderBy(value => value, StringComparer.Ordinal).ToArray();
        return new(manifest.AdapterId, manifest.AdapterCode, manifest.AdapterVersion,
            manifest.CustomerSystemProfile, manifest.ConnectorSubject, manifest.ConnectionVersion,
            InsuranceConnectorContract.ContractVersion,
            InsuranceConnectorContract.ConformanceSuiteVersion, passedOperations, scenarios,
            now, now.AddYears(1));
    }

    public static JsonElement RequestFor(string operation, Guid? executionScope = null)
    {
        var scope = executionScope is { } value && value != Guid.Empty
            ? value : Guid.Parse("11111111-1111-1111-1111-111111111111");
        var suffix = scope.ToString("N");
        return operation switch
        {
        InsuranceConnectorContract.FindPolicy => ToWire(
            new InsurancePolicyLookupRequest("POL-100", "insured-100", null,
                new DateOnly(2026, 1, 15), null)),
        InsuranceConnectorContract.ValidatePolicyCoverage => ToWire(
            new InsuranceCoverageValidationRequest("policy-100", new DateOnly(2026, 1, 15),
                "Property", "US-IL", null)),
        InsuranceConnectorContract.FindDuplicateClaims => ToWire(
            new InsuranceDuplicateClaimRequest("policy-100", new DateOnly(2026, 1, 15),
                "Property", [], null)),
        InsuranceConnectorContract.GetClaimFinancials => ToWire(
            new InsuranceClaimFinancialsRequest("claim-100")),
        InsuranceConnectorContract.CreateClaim => ToWire(
            new InsuranceClaimCreateRequest($"conformance-create-{suffix}", scope, scope,
                "policy-100", new DateOnly(2026, 1, 15), "Property", "US-IL",
                new Dictionary<string, string> { ["description"] = "Conformance claim" }, [])),
        InsuranceConnectorContract.UpdateClaimStatus => ToWire(
            new InsuranceClaimStatusUpdateRequest($"conformance-status-{suffix}", scope,
                "claim-100", "Open", "InReview", "approval-100", null)),
        InsuranceConnectorContract.SubmitApprovedPaymentInstruction => ToWire(
            new InsuranceApprovedPaymentInstructionRequest($"conformance-payment-{suffix}", scope,
                "claim-100", "approval-100", new InsuranceMoney(125m, "USD"), "payee-100",
                "Electronic", null)),
        InsuranceConnectorContract.GetPaymentStatus => ToWire(
            new InsurancePaymentStatusRequest("claim-100", "payment-100")),
        _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };
    }

    internal static JsonElement ToWire<T>(T value) =>
        JsonSerializer.SerializeToElement(value, ContractJson);

    internal static string RequiredWireString(JsonElement value, string name)
    {
        if (!TryProperty(value, name, out var property)
            || property.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(property.GetString()))
            throw new JsonException($"Canonical property '{name}' is missing.");
        return property.GetString()!;
    }

    public static InsuranceConnectorConformanceScenario EvaluateOperation(
        string operation, JsonElement first, JsonElement? replay)
    {
        var schemaValid = ValidResponse(operation, first)
            && (!RequiresIdempotency(operation) || replay.HasValue && ValidResponse(operation, replay.Value));
        var sensitiveOutputAbsent = !ContainsSensitiveProperty(first)
            && (!replay.HasValue || !ContainsSensitiveProperty(replay.Value));
        var idempotencyVerified = !RequiresIdempotency(operation)
            || replay.HasValue && SameMutationIdentity(operation, first, replay.Value);
        var passed = schemaValid && sensitiveOutputAbsent && idempotencyVerified;
        var failureCode = !schemaValid ? "CanonicalResponseSchemaInvalid"
            : !sensitiveOutputAbsent ? "SensitiveOutputDetected"
            : !idempotencyVerified ? "IdempotencyVerificationFailed"
            : null;
        return new(operation, schemaValid, idempotencyVerified, sensitiveOutputAbsent,
            passed, failureCode);
    }

    public static bool RequiresIdempotency(string operation) =>
        InsuranceConnectorContract.Operations.Single(value =>
            value.OperationCode == operation).RequiresIdempotencyKey;

    public static bool ValidateRuntimeResponse(
        string operation, JsonElement response, out string? failureCode)
    {
        if (!InsuranceConnectorContract.OperationCodes.Contains(operation)
            || !ValidResponse(operation, response))
        {
            failureCode = "InsuranceCanonicalResponseInvalid";
            return false;
        }
        if (ContainsSensitiveProperty(response))
        {
            failureCode = "InsuranceSensitiveOutputDetected";
            return false;
        }
        failureCode = null;
        return true;
    }

    public static bool ValidateRuntimeRequest(
        string operation, JsonElement request, out string? failureCode)
    {
        var valid = request.ValueKind == JsonValueKind.Object;
        try
        {
            valid = valid && operation switch
            {
                InsuranceConnectorContract.FindPolicy => ValidPolicyLookupRequest(request),
                InsuranceConnectorContract.ValidatePolicyCoverage => ValidCoverageRequest(request),
                InsuranceConnectorContract.FindDuplicateClaims => ValidDuplicateRequest(request),
                InsuranceConnectorContract.GetClaimFinancials => ValidFinancialsRequest(request),
                InsuranceConnectorContract.CreateClaim => ValidClaimCreateRequest(request),
                InsuranceConnectorContract.UpdateClaimStatus => ValidClaimStatusRequest(request),
                InsuranceConnectorContract.SubmitApprovedPaymentInstruction =>
                    ValidPaymentSubmissionRequest(request),
                InsuranceConnectorContract.GetPaymentStatus => ValidPaymentStatusRequest(request),
                _ => false
            };
        }
        catch (JsonException) { valid = false; }
        catch (NotSupportedException) { valid = false; }
        if (!valid || ContainsSensitiveProperty(request))
        {
            failureCode = "InsuranceCanonicalRequestInvalid";
            return false;
        }
        failureCode = null;
        return true;
    }

    public static bool ValidateRuntimeCorrelation(
        string operation, JsonElement request, JsonElement response, out string? failureCode)
    {
        static string? Text(JsonElement value, string name) =>
            TryProperty(value, name, out var property)
            && property.ValueKind == JsonValueKind.String ? property.GetString() : null;
        var valid = operation switch
        {
            InsuranceConnectorContract.GetClaimFinancials
                or InsuranceConnectorContract.UpdateClaimStatus =>
                string.Equals(Text(request, "ClaimId"), Text(response, "ClaimId"),
                    StringComparison.Ordinal),
            InsuranceConnectorContract.GetPaymentStatus =>
                string.Equals(Text(request, "ClaimId"), Text(response, "ClaimId"),
                    StringComparison.Ordinal)
                && string.Equals(Text(request, "PaymentId"), Text(response, "PaymentId"),
                    StringComparison.Ordinal),
            _ => true
        };
        failureCode = valid ? null : "InsuranceResponseCorrelationInvalid";
        return valid;
    }

    private static bool ValidResponse(string operation, JsonElement response)
    {
        if (response.ValueKind != JsonValueKind.Object) return false;
        try
        {
            return operation switch
            {
                InsuranceConnectorContract.FindPolicy => ValidPolicyLookup(response),
                InsuranceConnectorContract.ValidatePolicyCoverage => ValidCoverage(response),
                InsuranceConnectorContract.FindDuplicateClaims => ValidDuplicates(response),
                InsuranceConnectorContract.GetClaimFinancials => ValidFinancials(response),
                InsuranceConnectorContract.CreateClaim or InsuranceConnectorContract.UpdateClaimStatus =>
                    ValidClaimMutation(response),
                InsuranceConnectorContract.SubmitApprovedPaymentInstruction =>
                    ValidPaymentSubmission(response),
                InsuranceConnectorContract.GetPaymentStatus => ValidPaymentStatus(response),
                _ => false
            };
        }
        catch (JsonException) { return false; }
        catch (NotSupportedException) { return false; }
    }

    private static bool ValidPolicyLookupRequest(JsonElement request)
    {
        if (!HasProperties(request, "PolicyNumber", "InsuredExternalId", "ClaimantExternalId",
                "LossDate", "MatchAttributes")) return false;
        var value = request.Deserialize<InsurancePolicyLookupRequest>(ContractJson);
        return value is not null && value.LossDate != default
            && new[] { value.PolicyNumber, value.InsuredExternalId, value.ClaimantExternalId }
                .Any(item => ValidOptionalText(item, 200, requireOne: true))
            && ValidDictionary(value.MatchAttributes, 50, 500);
    }

    private static bool ValidCoverageRequest(JsonElement request)
    {
        if (!HasProperties(request, "PolicyId", "LossDate", "LossType", "Jurisdiction",
                "RiskAttributes")) return false;
        var value = request.Deserialize<InsuranceCoverageValidationRequest>(ContractJson);
        return value is not null && ValidText(value.PolicyId, 200)
            && value.LossDate != default && ValidText(value.LossType, 120)
            && ValidOptionalText(value.Jurisdiction, 120)
            && ValidDictionary(value.RiskAttributes, 50, 500);
    }

    private static bool ValidDuplicateRequest(JsonElement request)
    {
        if (!HasProperties(request, "PolicyId", "LossDate", "LossType", "PartyReferences",
                "MatchAttributes") || !ArrayHasShape(request, "PartyReferences", reference =>
                HasProperties(reference, "System", "Type", "Value"))) return false;
        var value = request.Deserialize<InsuranceDuplicateClaimRequest>(ContractJson);
        return value is not null && ValidText(value.PolicyId, 200)
            && value.LossDate != default && ValidText(value.LossType, 120)
            && ValidReferences(value.PartyReferences)
            && ValidDictionary(value.MatchAttributes, 50, 500);
    }

    private static bool ValidFinancialsRequest(JsonElement request)
    {
        if (!HasProperties(request, "ClaimId")) return false;
        var value = request.Deserialize<InsuranceClaimFinancialsRequest>(ContractJson);
        return value is not null && ValidText(value.ClaimId, 200);
    }

    private static bool ValidClaimCreateRequest(JsonElement request)
    {
        if (!HasProperties(request, "IdempotencyKey", "WorkflowInstanceId", "DocumentId",
                "PolicyId", "LossDate", "LossType", "Jurisdiction", "ClaimFields",
                "PartyReferences")
            || !ArrayHasShape(request, "PartyReferences", reference =>
                HasProperties(reference, "System", "Type", "Value"))) return false;
        var value = request.Deserialize<InsuranceClaimCreateRequest>(ContractJson);
        return value is not null && ValidText(value.IdempotencyKey, 120)
            && value.WorkflowInstanceId != Guid.Empty && value.DocumentId != Guid.Empty
            && ValidText(value.PolicyId, 200) && value.LossDate != default
            && ValidText(value.LossType, 120) && ValidOptionalText(value.Jurisdiction, 120)
            && ValidDictionary(value.ClaimFields, 100, 2000, allowNull: false)
            && ValidReferences(value.PartyReferences);
    }

    private static bool ValidClaimStatusRequest(JsonElement request)
    {
        if (!HasProperties(request, "IdempotencyKey", "WorkflowInstanceId", "ClaimId",
                "CurrentStatus", "TargetStatus", "ApprovalReference", "StatusFields"))
            return false;
        var value = request.Deserialize<InsuranceClaimStatusUpdateRequest>(ContractJson);
        return value is not null && ValidText(value.IdempotencyKey, 120)
            && value.WorkflowInstanceId != Guid.Empty && ValidText(value.ClaimId, 200)
            && ValidText(value.CurrentStatus, 80) && ValidText(value.TargetStatus, 80)
            && ValidText(value.ApprovalReference, 200)
            && ValidDictionary(value.StatusFields, 100, 2000);
    }

    private static bool ValidPaymentSubmissionRequest(JsonElement request)
    {
        if (!HasProperties(request, "IdempotencyKey", "WorkflowInstanceId", "ClaimId",
                "ApprovalReference", "Amount", "PayeeExternalId", "PaymentMethodCode",
                "PaymentFields") || !ObjectHasShape(request, "Amount", MoneyHasShape))
            return false;
        var value = request.Deserialize<InsuranceApprovedPaymentInstructionRequest>(ContractJson);
        return value is not null && ValidText(value.IdempotencyKey, 120)
            && value.WorkflowInstanceId != Guid.Empty && ValidText(value.ClaimId, 200)
            && ValidText(value.ApprovalReference, 200) && ValidMoney(value.Amount)
            && ValidText(value.PayeeExternalId, 200)
            && ValidText(value.PaymentMethodCode, 120)
            && ValidDictionary(value.PaymentFields, 100, 2000);
    }

    private static bool ValidPaymentStatusRequest(JsonElement request)
    {
        if (!HasProperties(request, "ClaimId", "PaymentId")) return false;
        var value = request.Deserialize<InsurancePaymentStatusRequest>(ContractJson);
        return value is not null && ValidText(value.ClaimId, 200)
            && ValidText(value.PaymentId, 200);
    }

    private static bool ValidPolicyLookup(JsonElement response)
    {
        if (!HasProperties(response, "Policies", "ResultSetComplete")
            || !ArrayHasShape(response, "Policies", policy =>
                HasProperties(policy, "PolicyId", "PolicyNumber", "Status", "EffectivePeriod",
                    "ExternalReferences")
                && ObjectHasShape(policy, "EffectivePeriod", period =>
                    HasProperties(period, "StartsOn", "EndsOn"))
                && ArrayHasShape(policy, "ExternalReferences", reference =>
                    HasProperties(reference, "System", "Type", "Value")))) return false;
        var value = response.Deserialize<InsurancePolicyLookupResponse>(ContractJson);
        return value?.Policies is { Count: <= 100 } policies
            && policies.All(policy => ValidText(policy.PolicyId, 200)
                && ValidText(policy.PolicyNumber, 200) && ValidText(policy.Status, 80)
                && policy.EffectivePeriod is not null
                && policy.EffectivePeriod.StartsOn != default
                && (policy.EffectivePeriod.EndsOn is null
                    || policy.EffectivePeriod.EndsOn >= policy.EffectivePeriod.StartsOn)
                && ValidReferences(policy.ExternalReferences));
    }

    private static bool ValidCoverage(JsonElement response)
    {
        if (!HasProperties(response, "PolicyInForce", "Decisions", "EvaluatedAt")
            || !ArrayHasShape(response, "Decisions", decision =>
                HasProperties(decision, "CoverageCode", "Covered", "Limit", "Deductible",
                    "DecisionCode", "Explanation")
                && NullableMoneyHasShape(decision, "Limit")
                && NullableMoneyHasShape(decision, "Deductible"))) return false;
        var value = response.Deserialize<InsuranceCoverageValidationResponse>(ContractJson);
        return value?.Decisions is { Count: <= 100 } decisions && value.EvaluatedAt != default
            && decisions.All(decision => ValidText(decision.CoverageCode, 120)
                && ValidText(decision.DecisionCode, 120)
                && (decision.Explanation is null || decision.Explanation.Length <= 2000)
                && (decision.Limit is null || ValidMoney(decision.Limit))
                && (decision.Deductible is null || ValidMoney(decision.Deductible)));
    }

    private static bool ValidDuplicates(JsonElement response)
    {
        if (!HasProperties(response, "Candidates")
            || !ArrayHasShape(response, "Candidates", candidate =>
                HasProperties(candidate, "ClaimId", "ClaimNumber", "MatchScore", "Status",
                    "MatchReasons")
                && ArrayHasShape(candidate, "MatchReasons",
                    reason => reason.ValueKind == JsonValueKind.String))) return false;
        var value = response.Deserialize<InsuranceDuplicateClaimResponse>(ContractJson);
        return value?.Candidates is { Count: <= 100 } candidates
            && candidates.All(candidate => ValidText(candidate.ClaimId, 200)
                && ValidText(candidate.ClaimNumber, 200) && ValidText(candidate.Status, 80)
                && candidate.MatchScore is >= 0 and <= 100
                && candidate.MatchReasons is { Count: <= 20 }
                && candidate.MatchReasons.All(reason => ValidText(reason, 240)));
    }

    private static bool ValidFinancials(JsonElement response)
    {
        if (!HasProperties(response, "ClaimId", "Incurred", "Paid", "OutstandingReserve", "AsOf"))
            return false;
        if (!ObjectHasShape(response, "Incurred", MoneyHasShape)
            || !ObjectHasShape(response, "Paid", MoneyHasShape)
            || !ObjectHasShape(response, "OutstandingReserve", MoneyHasShape)) return false;
        var value = response.Deserialize<InsuranceClaimFinancialsResponse>(ContractJson);
        return value is not null && ValidText(value.ClaimId, 200) && ValidMoney(value.Incurred)
            && ValidMoney(value.Paid) && ValidMoney(value.OutstandingReserve)
            && value.AsOf != default
            && string.Equals(value.Incurred.Currency, value.Paid.Currency, StringComparison.Ordinal)
            && string.Equals(value.Incurred.Currency, value.OutstandingReserve.Currency,
                StringComparison.Ordinal);
    }

    private static bool ValidClaimMutation(JsonElement response)
    {
        if (!HasProperties(response, "ClaimId", "ClaimNumber", "Status", "DuplicateRequest", "UpdatedAt"))
            return false;
        var value = response.Deserialize<InsuranceClaimMutationResponse>(ContractJson);
        return value is not null && ValidText(value.ClaimId, 200)
            && ValidText(value.ClaimNumber, 200) && ValidText(value.Status, 80)
            && value.UpdatedAt != default;
    }

    private static bool ValidPaymentSubmission(JsonElement response)
    {
        if (!HasProperties(response, "PaymentId", "Status", "DuplicateRequest", "SubmittedAt"))
            return false;
        var value = response.Deserialize<InsurancePaymentSubmissionResponse>(ContractJson);
        return value is not null && ValidText(value.PaymentId, 200)
            && ValidText(value.Status, 80) && value.SubmittedAt != default;
    }

    private static bool ValidPaymentStatus(JsonElement response)
    {
        if (!HasProperties(response, "ClaimId", "PaymentId", "Status", "Amount", "ProviderReference", "AsOf"))
            return false;
        if (!ObjectHasShape(response, "Amount", MoneyHasShape)) return false;
        var value = response.Deserialize<InsurancePaymentStatusResponse>(ContractJson);
        return value is not null && ValidText(value.ClaimId, 200)
            && ValidText(value.PaymentId, 200) && ValidText(value.Status, 80)
            && ValidMoney(value.Amount) && value.AsOf != default
            && (value.ProviderReference is null || value.ProviderReference.Length <= 240);
    }

    private static bool HasProperties(JsonElement value, params string[] names)
    {
        if (value.ValueKind != JsonValueKind.Object) return false;
        var properties = value.EnumerateObject().Select(property => property.Name).ToArray();
        var available = properties.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return properties.Length == names.Length && names.All(available.Contains);
    }

    private static bool TryProperty(JsonElement value, string name, out JsonElement property)
    {
        foreach (var candidate in value.EnumerateObject())
            if (string.Equals(candidate.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                property = candidate.Value;
                return true;
            }
        property = default;
        return false;
    }

    private static bool ObjectHasShape(
        JsonElement parent, string name, Func<JsonElement, bool> predicate) =>
        TryProperty(parent, name, out var value) && value.ValueKind == JsonValueKind.Object
        && predicate(value);

    private static bool ArrayHasShape(
        JsonElement parent, string name, Func<JsonElement, bool> predicate) =>
        TryProperty(parent, name, out var value) && value.ValueKind == JsonValueKind.Array
        && value.EnumerateArray().All(predicate);

    private static bool NullableMoneyHasShape(JsonElement parent, string name) =>
        TryProperty(parent, name, out var value)
        && (value.ValueKind == JsonValueKind.Null
            || value.ValueKind == JsonValueKind.Object && MoneyHasShape(value));

    private static bool MoneyHasShape(JsonElement value) =>
        HasProperties(value, "Amount", "Currency");

    private static bool ValidMoney(InsuranceMoney? value) => value is not null
        && value.Amount is >= 0 and <= 1_000_000_000m
        && value.Currency is { Length: 3 }
        && value.Currency.All(character => character is >= 'A' and <= 'Z');

    private static bool ValidReferences(IReadOnlyList<InsuranceExternalReference>? values) =>
        values is { Count: <= 100 } && values.All(value => ValidText(value.System, 80)
            && ValidText(value.Type, 80) && ValidText(value.Value, 240));

    private static bool ValidText(string? value, int maximum) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= maximum;

    private static bool ValidOptionalText(
        string? value, int maximum, bool requireOne = false) =>
        value is null ? !requireOne
            : value.Length <= maximum && (!requireOne || !string.IsNullOrWhiteSpace(value));

    private static bool ValidDictionary(
        IReadOnlyDictionary<string, string>? values,
        int maximumCount,
        int maximumValueLength,
        bool allowNull = true) =>
        values is null ? allowNull
            : values.Count <= maximumCount
              && values.All(value => value.Value is not null
                  && value.Value.Length <= maximumValueLength);

    private static bool SameMutationIdentity(string operation, JsonElement first, JsonElement replay)
    {
        if (!ValidResponse(operation, replay)) return false;
        return operation switch
        {
            InsuranceConnectorContract.CreateClaim or InsuranceConnectorContract.UpdateClaimStatus =>
                first.Deserialize<InsuranceClaimMutationResponse>(ContractJson) is { } left
                && replay.Deserialize<InsuranceClaimMutationResponse>(ContractJson) is { } right
                && left.ClaimId == right.ClaimId && left.ClaimNumber == right.ClaimNumber
                && right.DuplicateRequest,
            InsuranceConnectorContract.SubmitApprovedPaymentInstruction =>
                first.Deserialize<InsurancePaymentSubmissionResponse>(ContractJson) is { } left
                && replay.Deserialize<InsurancePaymentSubmissionResponse>(ContractJson) is { } right
                && left.PaymentId == right.PaymentId && right.DuplicateRequest,
            _ => true
        };
    }

    private static bool ContainsSensitiveProperty(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Array)
            return value.EnumerateArray().Any(ContainsSensitiveProperty);
        if (value.ValueKind != JsonValueKind.Object) return false;
        foreach (var property in value.EnumerateObject())
        {
            var name = property.Name.ToLowerInvariant();
            if (name.Contains("password") || name.Contains("secret") || name.Contains("token")
                || name.Contains("credential") || name.Contains("authorization")) return true;
            if (ContainsSensitiveProperty(property.Value)) return true;
        }
        return false;
    }
}

public static class InsuranceConnectorEvidenceCodec
{
    public static byte[] CanonicalBytes(InsuranceConnectorConformanceEvidence evidence)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("adapterId", evidence.AdapterId);
            writer.WriteString("adapterCode", evidence.AdapterCode);
            writer.WriteString("adapterVersion", evidence.AdapterVersion);
            writer.WriteString("customerSystemProfile", evidence.CustomerSystemProfile);
            if (evidence.ConnectionVersion is { } connectionVersion)
                writer.WriteNumber("connectionVersion", connectionVersion);
            writer.WriteString("contractVersion", evidence.ContractVersion);
            writer.WriteString("conformanceSuiteVersion", evidence.ConformanceSuiteVersion);
            writer.WritePropertyName("passedOperations");
            writer.WriteStartArray();
            foreach (var operation in evidence.PassedOperations.OrderBy(value => value, StringComparer.Ordinal))
                writer.WriteStringValue(operation);
            writer.WriteEndArray();
            writer.WritePropertyName("scenarios");
            writer.WriteStartArray();
            foreach (var scenario in evidence.Scenarios.OrderBy(value => value.OperationCode, StringComparer.Ordinal))
            {
                writer.WriteStartObject();
                writer.WriteString("operationCode", scenario.OperationCode);
                writer.WriteBoolean("schemaValid", scenario.SchemaValid);
                writer.WriteBoolean("idempotencyVerified", scenario.IdempotencyVerified);
                writer.WriteBoolean("sensitiveOutputAbsent", scenario.SensitiveOutputAbsent);
                writer.WriteBoolean("passed", scenario.Passed);
                if (scenario.FailureCode is null) writer.WriteNull("failureCode");
                else writer.WriteString("failureCode", scenario.FailureCode);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteString("issuedAt", evidence.IssuedAt.ToUniversalTime());
            writer.WriteString("expiresAt", evidence.ExpiresAt.ToUniversalTime());
            writer.WriteEndObject();
        }
        return stream.ToArray();
    }

    public static string Sha256(InsuranceConnectorConformanceEvidence evidence) =>
        Convert.ToHexString(SHA256.HashData(CanonicalBytes(evidence))).ToLowerInvariant();
}

public sealed class ReferenceInsuranceSandboxAdapter : IInsuranceConnectorSandboxAdapter
{
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private readonly Dictionary<string, InsuranceMoney> _payments = new(StringComparer.Ordinal);
    private readonly object _sync = new();
    private static readonly DateTimeOffset Timestamp = new(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);

    public InsuranceConnectorAdapterManifest Manifest { get; }

    public ReferenceInsuranceSandboxAdapter(
        Guid adapterId,
        string connectorSubject = "reference:connector",
        long? connectionVersion = null) => Manifest = new(adapterId,
        ReferenceInsuranceSandboxSettings.AdapterCode,
        ReferenceInsuranceSandboxSettings.AdapterVersion,
        "Contentverse deterministic sandbox",
        InsuranceConnectorContract.Operations.Select(value => value.OperationCode).ToArray())
        {
            ConnectorSubject = connectorSubject,
            ConnectionVersion = connectionVersion
        };

    public ValueTask<JsonElement> ExecuteAsync(
        string operationCode, JsonElement request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var response = operationCode switch
        {
            InsuranceConnectorContract.FindPolicy => InsuranceConnectorConformanceRunner.ToWire(
                new InsurancePolicyLookupResponse([new("policy-100", "POL-100", "Active",
                    new(new DateOnly(2025, 1, 1), new DateOnly(2026, 12, 31)), [])], true)),
            InsuranceConnectorContract.ValidatePolicyCoverage => InsuranceConnectorConformanceRunner.ToWire(
                new InsuranceCoverageValidationResponse(true,
                    [new("PROPERTY", true, new(250000m, "USD"), new(1000m, "USD"),
                        "Covered", null)], Timestamp)),
            InsuranceConnectorContract.FindDuplicateClaims => InsuranceConnectorConformanceRunner.ToWire(
                new InsuranceDuplicateClaimResponse([])),
            InsuranceConnectorContract.GetClaimFinancials => InsuranceConnectorConformanceRunner.ToWire(
                new InsuranceClaimFinancialsResponse(
                    InsuranceConnectorConformanceRunner.RequiredWireString(request, "claimId"),
                    new(10000m, "USD"),
                    new(2500m, "USD"), new(7500m, "USD"), Timestamp)),
            InsuranceConnectorContract.CreateClaim => CreateClaim(request),
            InsuranceConnectorContract.UpdateClaimStatus => UpdateClaimStatus(request),
            InsuranceConnectorContract.SubmitApprovedPaymentInstruction => PaymentMutation(request),
            InsuranceConnectorContract.GetPaymentStatus => PaymentStatus(request),
            _ => throw new ArgumentOutOfRangeException(nameof(operationCode))
        };
        return ValueTask.FromResult(response);
    }

    private JsonElement CreateClaim(JsonElement request)
    {
        var key = InsuranceConnectorConformanceRunner.RequiredWireString(request, "idempotencyKey");
        var suffix = StableSuffix(key);
        var duplicate = Seen($"claim-create:{key}");
        return InsuranceConnectorConformanceRunner.ToWire(
            new InsuranceClaimMutationResponse($"claim-{suffix}", $"CLM-{suffix.ToUpperInvariant()}",
                "Open", duplicate, Timestamp));
    }

    private JsonElement UpdateClaimStatus(JsonElement request)
    {
        var key = InsuranceConnectorConformanceRunner.RequiredWireString(request, "idempotencyKey");
        var claimId = InsuranceConnectorConformanceRunner.RequiredWireString(request, "claimId");
        var status = InsuranceConnectorConformanceRunner.RequiredWireString(request, "targetStatus");
        var duplicate = Seen($"claim-status:{key}");
        return InsuranceConnectorConformanceRunner.ToWire(
            new InsuranceClaimMutationResponse(claimId, ClaimNumber(claimId), status,
                duplicate, Timestamp));
    }

    private JsonElement PaymentMutation(JsonElement request)
    {
        var key = InsuranceConnectorConformanceRunner.RequiredWireString(request, "idempotencyKey");
        var paymentId = $"payment-{StableSuffix(key)}";
        var duplicate = Seen($"payment-submit:{key}");
        if (request.TryGetProperty("amount", out var amount)
            && amount.TryGetProperty("amount", out var numeric)
            && numeric.TryGetDecimal(out var value)
            && amount.TryGetProperty("currency", out var currency)
            && currency.ValueKind == JsonValueKind.String)
            lock (_sync)
                _payments[paymentId] = new(value, currency.GetString()!);
        return InsuranceConnectorConformanceRunner.ToWire(
            new InsurancePaymentSubmissionResponse(paymentId, "Submitted", duplicate, Timestamp));
    }

    private JsonElement PaymentStatus(JsonElement request)
    {
        var claimId = InsuranceConnectorConformanceRunner.RequiredWireString(request, "claimId");
        var paymentId = InsuranceConnectorConformanceRunner.RequiredWireString(request, "paymentId");
        InsuranceMoney amount;
        lock (_sync)
            amount = _payments.GetValueOrDefault(paymentId) ?? new(125m, "USD");
        return InsuranceConnectorConformanceRunner.ToWire(
            new InsurancePaymentStatusResponse(claimId, paymentId, "Settled", amount,
                $"PAY-{StableSuffix(paymentId).ToUpperInvariant()}", Timestamp));
    }

    private bool Seen(string key)
    {
        lock (_sync) return !_seen.Add(key);
    }

    private static string StableSuffix(string value) => Convert.ToHexString(
        SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value)))[..10].ToLowerInvariant();

    private static string ClaimNumber(string claimId) =>
        $"CLM-{StableSuffix(claimId).ToUpperInvariant()}";
}
