namespace Contentverse.Modules.Configuration;

public enum InsuranceConnectorRiskClass
{
    ReadOnly,
    ReversibleWrite,
    GovernedBusinessUpdate,
    IrreversibleFinancialAction
}

public enum InsuranceConnectorCertificationStatus
{
    Draft,
    Certified,
    Active,
    Suspended,
    Revoked,
    Expired
}

public enum InsuranceConnectorCertificationEventType
{
    DraftSaved,
    Certified,
    Activated,
    Suspended,
    Revoked
}

public sealed record InsuranceConnectorOperationDescriptor(
    string OperationCode,
    string ContractVersion,
    InsuranceConnectorRiskClass RiskClass,
    bool RequiresIdempotencyKey,
    bool RequiresBusinessApproval,
    string RequestSchema,
    string ResponseSchema);

public static class InsuranceConnectorContract
{
    public const string ContractVersion = "1.0";
    public const string ConformanceSuiteVersion = "1.1";
    public const string SchemaCatalogPath =
        "/admin/integrations/insurance-connectors/contract/schema";

    public const string FindPolicy = "insurance.policy.find";
    public const string ValidatePolicyCoverage = "insurance.policy.coverage.validate";
    public const string FindDuplicateClaims = "insurance.claim.duplicates.find";
    public const string GetClaimFinancials = "insurance.claim.financials.get";
    public const string CreateClaim = "insurance.claim.create";
    public const string UpdateClaimStatus = "insurance.claim.status.update";
    public const string SubmitApprovedPaymentInstruction = "insurance.payment.approved.submit";
    public const string GetPaymentStatus = "insurance.payment.status.get";

    public static readonly IReadOnlyList<InsuranceConnectorOperationDescriptor> Operations =
    [
        Operation(FindPolicy, InsuranceConnectorRiskClass.ReadOnly, false, false,
            "InsurancePolicyLookupRequest", "InsurancePolicyLookupResponse"),
        Operation(ValidatePolicyCoverage, InsuranceConnectorRiskClass.ReadOnly, false, false,
            "InsuranceCoverageValidationRequest", "InsuranceCoverageValidationResponse"),
        Operation(FindDuplicateClaims, InsuranceConnectorRiskClass.ReadOnly, false, false,
            "InsuranceDuplicateClaimRequest", "InsuranceDuplicateClaimResponse"),
        Operation(GetClaimFinancials, InsuranceConnectorRiskClass.ReadOnly, false, false,
            "InsuranceClaimFinancialsRequest", "InsuranceClaimFinancialsResponse"),
        Operation(CreateClaim, InsuranceConnectorRiskClass.GovernedBusinessUpdate, true, true,
            "InsuranceClaimCreateRequest", "InsuranceClaimMutationResponse"),
        Operation(UpdateClaimStatus, InsuranceConnectorRiskClass.GovernedBusinessUpdate, true, true,
            "InsuranceClaimStatusUpdateRequest", "InsuranceClaimMutationResponse"),
        Operation(SubmitApprovedPaymentInstruction,
            InsuranceConnectorRiskClass.IrreversibleFinancialAction, true, true,
            "InsuranceApprovedPaymentInstructionRequest", "InsurancePaymentSubmissionResponse"),
        Operation(GetPaymentStatus, InsuranceConnectorRiskClass.ReadOnly, false, false,
            "InsurancePaymentStatusRequest", "InsurancePaymentStatusResponse")
    ];

    public static readonly IReadOnlySet<string> OperationCodes = Operations
        .Select(value => value.OperationCode)
        .ToHashSet(StringComparer.Ordinal);

    public static readonly IReadOnlySet<string> CoreOperationCodes = new HashSet<string>(
        [FindPolicy, ValidatePolicyCoverage, FindDuplicateClaims, GetClaimFinancials,
            CreateClaim, UpdateClaimStatus], StringComparer.Ordinal);

    public static bool IsFinancial(string operationCode) =>
        string.Equals(operationCode, SubmitApprovedPaymentInstruction, StringComparison.Ordinal);

    private static InsuranceConnectorOperationDescriptor Operation(
        string code, InsuranceConnectorRiskClass risk, bool idempotency, bool approval,
        string request, string response) =>
        new(code, ContractVersion, risk, idempotency, approval,
            $"{SchemaCatalogPath}#/$defs/{request}",
            $"{SchemaCatalogPath}#/$defs/{response}");
}

// Canonical payloads deliberately use insurer-neutral identifiers. Customer-specific field,
// status, and code translations belong in the adapter mapping, not in workflow definitions.
public sealed record InsuranceExternalReference(string System, string Type, string Value);
public sealed record InsuranceMoney(decimal Amount, string Currency);
public sealed record InsuranceDateRange(DateOnly StartsOn, DateOnly? EndsOn);

public sealed record InsurancePolicyLookupRequest(
    string? PolicyNumber, string? InsuredExternalId, string? ClaimantExternalId,
    DateOnly LossDate, IReadOnlyDictionary<string, string>? MatchAttributes);
public sealed record InsurancePolicySummary(
    string PolicyId, string PolicyNumber, string Status, InsuranceDateRange EffectivePeriod,
    IReadOnlyList<InsuranceExternalReference> ExternalReferences);
public sealed record InsurancePolicyLookupResponse(
    IReadOnlyList<InsurancePolicySummary> Policies, bool ResultSetComplete);

public sealed record InsuranceCoverageValidationRequest(
    string PolicyId, DateOnly LossDate, string LossType, string? Jurisdiction,
    IReadOnlyDictionary<string, string>? RiskAttributes);
public sealed record InsuranceCoverageDecision(
    string CoverageCode, bool Covered, InsuranceMoney? Limit, InsuranceMoney? Deductible,
    string DecisionCode, string? Explanation);
public sealed record InsuranceCoverageValidationResponse(
    bool PolicyInForce, IReadOnlyList<InsuranceCoverageDecision> Decisions,
    DateTimeOffset EvaluatedAt);

public sealed record InsuranceDuplicateClaimRequest(
    string PolicyId, DateOnly LossDate, string LossType,
    IReadOnlyList<InsuranceExternalReference> PartyReferences,
    IReadOnlyDictionary<string, string>? MatchAttributes);
public sealed record InsuranceDuplicateClaimCandidate(
    string ClaimId, string ClaimNumber, decimal MatchScore, string Status,
    IReadOnlyList<string> MatchReasons);
public sealed record InsuranceDuplicateClaimResponse(
    IReadOnlyList<InsuranceDuplicateClaimCandidate> Candidates);

public sealed record InsuranceClaimFinancialsRequest(string ClaimId);
public sealed record InsuranceClaimFinancialsResponse(
    string ClaimId, InsuranceMoney Incurred, InsuranceMoney Paid,
    InsuranceMoney OutstandingReserve, DateTimeOffset AsOf);

public sealed record InsuranceClaimCreateRequest(
    string IdempotencyKey, Guid WorkflowInstanceId, Guid DocumentId, string PolicyId,
    DateOnly LossDate, string LossType, string? Jurisdiction,
    IReadOnlyDictionary<string, string> ClaimFields,
    IReadOnlyList<InsuranceExternalReference> PartyReferences);
public sealed record InsuranceClaimStatusUpdateRequest(
    string IdempotencyKey, Guid WorkflowInstanceId, string ClaimId,
    string CurrentStatus, string TargetStatus, string ApprovalReference,
    IReadOnlyDictionary<string, string>? StatusFields);
public sealed record InsuranceClaimMutationResponse(
    string ClaimId, string ClaimNumber, string Status, bool DuplicateRequest,
    DateTimeOffset UpdatedAt);

public sealed record InsuranceApprovedPaymentInstructionRequest(
    string IdempotencyKey, Guid WorkflowInstanceId, string ClaimId,
    string ApprovalReference, InsuranceMoney Amount, string PayeeExternalId,
    string PaymentMethodCode, IReadOnlyDictionary<string, string>? PaymentFields);
public sealed record InsurancePaymentSubmissionResponse(
    string PaymentId, string Status, bool DuplicateRequest, DateTimeOffset SubmittedAt);
public sealed record InsurancePaymentStatusRequest(string ClaimId, string PaymentId);
public sealed record InsurancePaymentStatusResponse(
    string ClaimId, string PaymentId, string Status, InsuranceMoney Amount,
    string? ProviderReference, DateTimeOffset AsOf);

public sealed record InsuranceConnectorAdapter(
    Guid AdapterId,
    string TenantId,
    Guid ConnectionId,
    string AdapterCode,
    string AdapterVersion,
    string ContractVersion,
    string CustomerSystemProfile,
    string? ConnectorSubject,
    InsuranceConnectorCertificationStatus Status,
    IReadOnlyList<string> SupportedOperations,
    IReadOnlyList<string> CertifiedOperations,
    string? ConformanceSuiteVersion,
    string? EvidenceSha256,
    string? EvidenceSignature,
    string? EvidenceSigningKeyId,
    string? CertifiedBy,
    DateTimeOffset? CertifiedAt,
    DateTimeOffset? CertificationExpiresAt,
    long? CertifiedConnectionVersion,
    bool FinancialActionsEnabled,
    string? BusinessApprovalReference,
    string? ActivatedBy,
    DateTimeOffset? ActivatedAt,
    long Version,
    string CreatedBy,
    string UpdatedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public enum InsuranceConnectorComplianceState
{
    Eligible,
    Expiring,
    Inactive,
    CertificationMissing,
    ConnectorIdentityUnbound,
    Expired,
    ConfigurationChanged,
    ContractOutdated,
    EvidenceInvalid,
    OperationCoverageIncomplete
}

public sealed record InsuranceConnectorComplianceAssessment(
    Guid AdapterId,
    Guid ConnectionId,
    string AdapterCode,
    string AdapterVersion,
    string CustomerSystemProfile,
    InsuranceConnectorCertificationStatus PersistedStatus,
    InsuranceConnectorComplianceState ComplianceState,
    bool RuntimeEligible,
    bool SupportsFinancialActions,
    bool FinancialActionsEligible,
    IReadOnlyList<string> IssueCodes,
    string ContractVersion,
    string? ConformanceSuiteVersion,
    IReadOnlyList<string> CertifiedOperations,
    DateTimeOffset? CertificationExpiresAt,
    long? CertifiedConnectionVersion,
    long? CurrentConnectionVersion,
    DateTimeOffset AssessedAt);

public sealed record InsuranceConnectorCertificationEvent(
    Guid EventId,
    string TenantId,
    Guid AdapterId,
    Guid ConnectionId,
    InsuranceConnectorCertificationEventType EventType,
    string AdapterCode,
    string AdapterVersion,
    string ContractVersion,
    string CustomerSystemProfile,
    string? ConformanceSuiteVersion,
    IReadOnlyList<string> OperationCodes,
    string? EvidenceSha256,
    string? EvidenceSigningKeyId,
    DateTimeOffset? CertificationExpiresAt,
    long? CertifiedConnectionVersion,
    bool FinancialActionsEnabled,
    string? BusinessApprovalReference,
    string? Reason,
    string ActorUserId,
    DateTimeOffset OccurredAt);

public sealed record SaveInsuranceConnectorAdapterCommand(
    Guid AdapterId,
    string TenantId,
    Guid ConnectionId,
    string AdapterCode,
    string AdapterVersion,
    string CustomerSystemProfile,
    string ConnectorSubject,
    IReadOnlyList<string> SupportedOperations,
    long? ExpectedVersion,
    string UserId);

public sealed record CertifyInsuranceConnectorAdapterCommand(
    Guid AdapterId,
    string TenantId,
    IReadOnlyList<string> PassedOperations,
    string ConformanceSuiteVersion,
    string EvidenceSha256,
    string EvidenceSignature,
    string EvidenceSigningKeyId,
    long ConnectionVersion,
    DateTimeOffset ExpiresAt,
    long ExpectedVersion,
    string UserId);

public sealed record ActivateInsuranceConnectorAdapterCommand(
    Guid AdapterId,
    string TenantId,
    bool EnableFinancialActions,
    string? BusinessApprovalReference,
    long ExpectedVersion,
    string UserId);

public static class InsuranceConnectorCertificationValidator
{
    public static IReadOnlyList<string> Validate(SaveInsuranceConnectorAdapterCommand command)
    {
        var errors = new List<string>();
        if (command.AdapterId == Guid.Empty || command.ConnectionId == Guid.Empty)
            errors.Add("Adapter and connection identifiers are required.");
        if (!ValidCode(command.AdapterCode, 80))
            errors.Add("Adapter code must contain only lowercase letters, numbers, dots, or hyphens.");
        if (!ValidVersion(command.AdapterVersion))
            errors.Add("Adapter version must be a numeric semantic version such as 1.0.0.");
        if (string.IsNullOrWhiteSpace(command.CustomerSystemProfile)
            || command.CustomerSystemProfile.Trim().Length > 160)
            errors.Add("Customer system profile is required and cannot exceed 160 characters.");
        if (string.IsNullOrWhiteSpace(command.ConnectorSubject)
            || command.ConnectorSubject.Trim().Length > 200)
            errors.Add("A dedicated connector identity subject is required and cannot exceed 200 characters.");
        if (string.Equals(command.ConnectorSubject.Trim(), command.UserId,
                StringComparison.Ordinal))
            errors.Add("The connector identity must be separate from the administrator saving the adapter.");
        ValidateOperations(command.SupportedOperations, errors);
        if (!InsuranceConnectorContract.CoreOperationCodes.IsSubsetOf(command.SupportedOperations))
            errors.Add("An insurance claims adapter must declare every core claims operation.");
        return errors;
    }

    public static IReadOnlyList<string> Validate(
        CertifyInsuranceConnectorAdapterCommand command, InsuranceConnectorAdapter adapter,
        DateTimeOffset now)
    {
        var errors = new List<string>();
        ValidateOperations(command.PassedOperations, errors);
        if (!string.Equals(command.ConformanceSuiteVersion,
                InsuranceConnectorContract.ConformanceSuiteVersion, StringComparison.Ordinal))
            errors.Add("The conformance suite version does not match the canonical contract.");
        var hash = command.EvidenceSha256?.Trim();
        if (hash?.Length != 64 || hash.Any(value => !Uri.IsHexDigit(value)))
            errors.Add("Conformance evidence must be identified by a SHA-256 hash.");
        if (string.IsNullOrWhiteSpace(command.EvidenceSignature)
            || command.EvidenceSignature.Length is < 43 or > 512)
            errors.Add("Signed conformance evidence is required.");
        if (string.IsNullOrWhiteSpace(command.EvidenceSigningKeyId)
            || command.EvidenceSigningKeyId.Length > 120)
            errors.Add("A conformance evidence signing key identifier is required.");
        if (command.ConnectionVersion < 1)
            errors.Add("Conformance evidence must identify the tested connection configuration version.");
        if (command.ExpiresAt <= now || command.ExpiresAt > now.AddYears(2))
            errors.Add("Certification expiry must be in the future and no more than two years away.");
        if (!adapter.SupportedOperations.ToHashSet(StringComparer.Ordinal)
                .SetEquals(command.PassedOperations))
            errors.Add("Every declared adapter operation must pass the conformance suite.");
        return errors;
    }

    public static IReadOnlyList<string> Validate(
        ActivateInsuranceConnectorAdapterCommand command, InsuranceConnectorAdapter adapter,
        DateTimeOffset now)
    {
        var errors = new List<string>();
        if (adapter.Status != InsuranceConnectorCertificationStatus.Certified)
            errors.Add("Only a certified adapter can be activated.");
        if (string.IsNullOrWhiteSpace(adapter.ConnectorSubject))
            errors.Add("Bind a dedicated connector identity and recertify the adapter before activation.");
        if (adapter.CertificationExpiresAt is null || adapter.CertificationExpiresAt <= now)
            errors.Add("Adapter certification is expired.");
        if (!string.Equals(adapter.ContractVersion, InsuranceConnectorContract.ContractVersion,
                StringComparison.Ordinal)
            || !string.Equals(adapter.ConformanceSuiteVersion,
                InsuranceConnectorContract.ConformanceSuiteVersion, StringComparison.Ordinal))
            errors.Add("Adapter certification does not use the current canonical contract and conformance suite.");
        if (!adapter.SupportedOperations.ToHashSet(StringComparer.Ordinal)
                .SetEquals(adapter.CertifiedOperations))
            errors.Add("Every supported operation must be certified before activation.");
        var supportsFinancial = adapter.SupportedOperations.Any(InsuranceConnectorContract.IsFinancial);
        if (command.EnableFinancialActions && !supportsFinancial)
            errors.Add("The adapter does not declare the payment submission operation.");
        if (command.EnableFinancialActions
            && (string.IsNullOrWhiteSpace(command.BusinessApprovalReference)
                || command.BusinessApprovalReference.Trim().Length > 200))
            errors.Add("Financial actions require a separate customer business approval reference.");
        return errors;
    }

    private static void ValidateOperations(IReadOnlyList<string> operations, List<string> errors)
    {
        if (operations.Count == 0 || operations.Count > InsuranceConnectorContract.Operations.Count)
            errors.Add("At least one canonical operation is required.");
        if (operations.Any(value => !InsuranceConnectorContract.OperationCodes.Contains(value)))
            errors.Add("The adapter contains an unknown canonical operation.");
        if (operations.Count != operations.Distinct(StringComparer.Ordinal).Count())
            errors.Add("Canonical operations cannot be duplicated.");
    }

    private static bool ValidCode(string? value, int maximum) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= maximum
        && char.IsAsciiLetterOrDigit(value[0])
        && value.All(character => character is >= 'a' and <= 'z' || char.IsDigit(character)
            || character is '.' or '-');

    private static bool ValidVersion(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 32) return false;
        var parts = value.Split('.');
        return parts.Length is >= 2 and <= 4
            && parts.All(part => part.Length > 0 && part.All(char.IsDigit));
    }
}
