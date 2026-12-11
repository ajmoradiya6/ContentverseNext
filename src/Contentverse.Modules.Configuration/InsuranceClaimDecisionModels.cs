using System.Security.Cryptography;
using System.Text.Json;

namespace Contentverse.Modules.Configuration;

public enum InsuranceClaimDecisionPolicyStatus { Draft, Active, Superseded, Archived }
public enum InsuranceClaimDecisionOutcome { Proceed, ManualReview, Reject }
public enum InsuranceClaimDecisionDimension
{
    Coverage,
    Duplicate,
    FraudRisk,
    ReserveAuthority,
    PaymentAuthority
}

public sealed record InsuranceClaimDecisionPolicyDefinition(
    bool RequirePolicyInForce,
    bool RequireCoverageConfirmation,
    decimal DuplicateReviewScore,
    decimal DuplicateRejectScore,
    decimal FraudReviewScore,
    decimal FraudRejectScore,
    bool AutomaticallyRejectHighConfidenceDuplicates,
    bool AutomaticallyRejectHighFraudRisk,
    bool RequireReserveWithinAuthority,
    bool RequirePaymentWithinAuthority,
    decimal? MaximumAutomaticPaymentAmount,
    IReadOnlyList<string> AllowedCurrencies,
    IReadOnlyList<string> PaymentEligibleClaimStatuses,
    bool RequirePaymentBusinessApprovalReference,
    string? AutomaticRejectionApprovalReference);

public sealed record InsuranceClaimDecisionPolicy(
    Guid PolicyId, string TenantId, string PolicyCode, int VersionNumber,
    string Name, string? Description, InsuranceClaimDecisionPolicyStatus Status,
    InsuranceClaimDecisionPolicyDefinition Definition, long Version,
    string CreatedBy, string UpdatedBy, DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt, DateTimeOffset? ActivatedAt);

public sealed record InsuranceClaimDecisionPolicyEvent(
    Guid EventId, string TenantId, Guid PolicyId, string PolicyCode,
    int VersionNumber, InsuranceClaimDecisionPolicyStatus? PreviousStatus,
    InsuranceClaimDecisionPolicyStatus CurrentStatus, string Name,
    InsuranceClaimDecisionPolicyDefinition Definition, string ActorUserId,
    DateTimeOffset OccurredAt);

public sealed record InsuranceClaimDecisionContext(
    string? ClaimId, Guid? DocumentId, Guid? WorkflowInstanceId,
    bool? PolicyInForce, bool? CoverageConfirmed,
    decimal? HighestDuplicateScore, decimal? FraudRiskScore,
    InsuranceMoney? RequestedReserve, InsuranceMoney? ReserveAuthority,
    InsuranceMoney? RequestedPayment, InsuranceMoney? PaymentAuthority,
    string? ClaimStatus, string? BusinessApprovalReference);

public sealed record InsuranceClaimDimensionDecision(
    InsuranceClaimDecisionDimension Dimension,
    InsuranceClaimDecisionOutcome Outcome,
    string DecisionCode,
    decimal? ObservedValue,
    decimal? Threshold);

public sealed record InsuranceClaimDecision(
    Guid DecisionId, string TenantId, Guid PolicyId, string PolicyCode,
    int PolicyVersionNumber, string ContextSha256,
    InsuranceClaimDecisionOutcome Outcome,
    IReadOnlyList<InsuranceClaimDimensionDecision> Dimensions,
    string? ClaimId, Guid? DocumentId, Guid? WorkflowInstanceId,
    string EvaluatedBy, DateTimeOffset EvaluatedAt);

public sealed record SaveInsuranceClaimDecisionPolicyCommand(
    Guid PolicyId, string TenantId, string PolicyCode, string Name,
    string? Description, InsuranceClaimDecisionPolicyDefinition Definition,
    long? ExpectedVersion, string UserId);

public sealed record RecordInsuranceClaimDecisionCommand(
    Guid DecisionId, string TenantId, InsuranceClaimDecisionPolicy Policy,
    InsuranceClaimDecisionContext Context, InsuranceClaimDecisionOutcome Outcome,
    IReadOnlyList<InsuranceClaimDimensionDecision> Dimensions, string UserId);

public interface IInsuranceClaimDecisionRepository
{
    ValueTask<IReadOnlyList<InsuranceClaimDecisionPolicy>> ListPoliciesAsync(
        string tenantId, CancellationToken cancellationToken = default);
    ValueTask<InsuranceClaimDecisionPolicy?> FindPolicyAsync(
        string tenantId, Guid policyId, CancellationToken cancellationToken = default);
    ValueTask<InsuranceClaimDecisionPolicy?> FindActivePolicyAsync(
        string tenantId, string policyCode, CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<InsuranceClaimDecisionPolicyEvent>> ListPolicyEventsAsync(
        string tenantId, Guid policyId, CancellationToken cancellationToken = default);
    ValueTask<InsuranceClaimDecisionPolicy> SaveDraftAsync(
        SaveInsuranceClaimDecisionPolicyCommand command,
        CancellationToken cancellationToken = default);
    ValueTask<InsuranceClaimDecisionPolicy> ActivateAsync(
        string tenantId, Guid policyId, long expectedVersion, string userId,
        CancellationToken cancellationToken = default);
    ValueTask<InsuranceClaimDecisionPolicy> ArchiveAsync(
        string tenantId, Guid policyId, long expectedVersion, string userId,
        CancellationToken cancellationToken = default);
    ValueTask<InsuranceClaimDecision> RecordDecisionAsync(
        RecordInsuranceClaimDecisionCommand command,
        CancellationToken cancellationToken = default);
    ValueTask<IReadOnlyList<InsuranceClaimDecision>> ListDecisionsAsync(
        string tenantId, Guid? documentId, int limit,
        CancellationToken cancellationToken = default);
}

public static class InsuranceClaimDecisionPolicyValidator
{
    public static IReadOnlyList<string> Validate(SaveInsuranceClaimDecisionPolicyCommand value)
    {
        var errors = new List<string>();
        if (value.PolicyId == Guid.Empty) errors.Add("Policy identifier is required.");
        if (string.IsNullOrWhiteSpace(value.PolicyCode) || value.PolicyCode.Length > 80
            || !char.IsAsciiLetterOrDigit(value.PolicyCode[0])
            || value.PolicyCode.Any(character => !(char.IsAsciiLetterOrDigit(character)
                || character is '-' or '_' or '.')))
            errors.Add("Policy code is invalid.");
        if (string.IsNullOrWhiteSpace(value.Name) || value.Name.Length > 160)
            errors.Add("Policy name is required and cannot exceed 160 characters.");
        if (value.Description?.Length > 1000) errors.Add("Policy description is too long.");
        var definition = value.Definition;
        Threshold(definition.DuplicateReviewScore, definition.DuplicateRejectScore,
            "Duplicate", errors);
        Threshold(definition.FraudReviewScore, definition.FraudRejectScore,
            "Fraud risk", errors);
        if (definition.MaximumAutomaticPaymentAmount is < 0 or > 1_000_000_000m)
            errors.Add("Maximum automatic payment amount is invalid.");
        if (definition.AllowedCurrencies is null
            || definition.AllowedCurrencies.Count is < 1 or > 20
            || definition.AllowedCurrencies.Any(currency => currency.Length != 3
                || currency.Any(character => character is < 'A' or > 'Z')))
            errors.Add("Allowed currencies must contain one to twenty uppercase ISO currency codes.");
        if (definition.PaymentEligibleClaimStatuses is null
            || definition.PaymentEligibleClaimStatuses.Count is < 1 or > 30
            || definition.PaymentEligibleClaimStatuses.Any(status =>
                string.IsNullOrWhiteSpace(status) || status.Length > 80))
            errors.Add("Payment-eligible claim statuses are invalid.");
        if ((definition.AutomaticallyRejectHighConfidenceDuplicates
                || definition.AutomaticallyRejectHighFraudRisk)
            && string.IsNullOrWhiteSpace(definition.AutomaticRejectionApprovalReference))
            errors.Add("Automatic rejection requires a governance approval reference.");
        if (definition.AutomaticRejectionApprovalReference?.Length > 200)
            errors.Add("Automatic rejection approval reference is too long.");
        return errors;
    }

    private static void Threshold(decimal review, decimal reject, string label, List<string> errors)
    {
        if (review is < 0 or > 100 || reject is < 0 or > 100 || reject < review)
            errors.Add($"{label} thresholds must be between 0 and 100 with reject at or above review.");
    }
}

public static class InsuranceClaimDecisionEngine
{
    public static (InsuranceClaimDecisionOutcome Outcome,
        IReadOnlyList<InsuranceClaimDimensionDecision> Dimensions) Evaluate(
        InsuranceClaimDecisionPolicyDefinition policy, InsuranceClaimDecisionContext context)
    {
        var decisions = new List<InsuranceClaimDimensionDecision>
        {
            Coverage(policy, context),
            Score(InsuranceClaimDecisionDimension.Duplicate, context.HighestDuplicateScore,
                policy.DuplicateReviewScore, policy.DuplicateRejectScore,
                policy.AutomaticallyRejectHighConfidenceDuplicates,
                "DuplicateClear", "DuplicateReviewRequired", "DuplicateRejected"),
            Score(InsuranceClaimDecisionDimension.FraudRisk, context.FraudRiskScore,
                policy.FraudReviewScore, policy.FraudRejectScore,
                policy.AutomaticallyRejectHighFraudRisk,
                "FraudRiskClear", "FraudReviewRequired", "FraudRiskRejected"),
            Authority(InsuranceClaimDecisionDimension.ReserveAuthority,
                context.RequestedReserve, context.ReserveAuthority,
                policy.RequireReserveWithinAuthority, policy.AllowedCurrencies,
                "ReserveWithinAuthority", "ReserveAuthorityReviewRequired"),
            Payment(policy, context)
        };
        var outcome = decisions.Any(value => value.Outcome == InsuranceClaimDecisionOutcome.Reject)
            ? InsuranceClaimDecisionOutcome.Reject
            : decisions.Any(value => value.Outcome == InsuranceClaimDecisionOutcome.ManualReview)
                ? InsuranceClaimDecisionOutcome.ManualReview
                : InsuranceClaimDecisionOutcome.Proceed;
        return (outcome, decisions);
    }

    public static string ContextSha256(InsuranceClaimDecisionContext context) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(context)))
            .ToLowerInvariant();

    private static InsuranceClaimDimensionDecision Coverage(
        InsuranceClaimDecisionPolicyDefinition policy, InsuranceClaimDecisionContext context)
    {
        if (policy.RequirePolicyInForce && context.PolicyInForce is not true)
            return Decision(InsuranceClaimDecisionDimension.Coverage,
                InsuranceClaimDecisionOutcome.Reject, "PolicyNotInForce");
        if (policy.RequireCoverageConfirmation && context.CoverageConfirmed is not true)
            return Decision(InsuranceClaimDecisionDimension.Coverage,
                context.CoverageConfirmed is false ? InsuranceClaimDecisionOutcome.Reject
                    : InsuranceClaimDecisionOutcome.ManualReview,
                context.CoverageConfirmed is false ? "CoverageNotConfirmed"
                    : "CoverageEvidenceMissing");
        return Decision(InsuranceClaimDecisionDimension.Coverage,
            InsuranceClaimDecisionOutcome.Proceed, "CoverageConfirmed");
    }

    private static InsuranceClaimDimensionDecision Score(
        InsuranceClaimDecisionDimension dimension, decimal? value,
        decimal review, decimal reject, bool autoReject,
        string clearCode, string reviewCode, string rejectCode)
    {
        if (value is null || value is < 0 or > 100)
            return new(dimension, InsuranceClaimDecisionOutcome.ManualReview,
                "RiskScoreMissingOrInvalid", value, review);
        if (value >= reject)
            return new(dimension, autoReject ? InsuranceClaimDecisionOutcome.Reject
                : InsuranceClaimDecisionOutcome.ManualReview,
                autoReject ? rejectCode : reviewCode, value, reject);
        return value >= review
            ? new(dimension, InsuranceClaimDecisionOutcome.ManualReview, reviewCode, value, review)
            : new(dimension, InsuranceClaimDecisionOutcome.Proceed, clearCode, value, review);
    }

    private static InsuranceClaimDimensionDecision Authority(
        InsuranceClaimDecisionDimension dimension, InsuranceMoney? requested,
        InsuranceMoney? authority, bool required, IReadOnlyList<string> currencies,
        string proceedCode, string reviewCode)
    {
        if (requested is null || requested.Amount <= 0) return Decision(dimension,
            InsuranceClaimDecisionOutcome.Proceed, "NoAmountRequested");
        if (!currencies.Contains(requested.Currency, StringComparer.Ordinal))
            return new(dimension, InsuranceClaimDecisionOutcome.ManualReview,
                "CurrencyNotAllowed", requested.Amount, null);
        if (!required) return new(dimension, InsuranceClaimDecisionOutcome.Proceed,
            proceedCode, requested.Amount, authority?.Amount);
        if (authority is null || authority.Currency != requested.Currency
            || requested.Amount > authority.Amount)
            return new(dimension, InsuranceClaimDecisionOutcome.ManualReview,
                reviewCode, requested.Amount, authority?.Amount);
        return new(dimension, InsuranceClaimDecisionOutcome.Proceed,
            proceedCode, requested.Amount, authority.Amount);
    }

    private static InsuranceClaimDimensionDecision Payment(
        InsuranceClaimDecisionPolicyDefinition policy, InsuranceClaimDecisionContext context)
    {
        if (context.RequestedPayment is null || context.RequestedPayment.Amount <= 0)
            return Decision(InsuranceClaimDecisionDimension.PaymentAuthority,
                InsuranceClaimDecisionOutcome.Proceed, "NoPaymentRequested");
        if (policy.RequirePaymentBusinessApprovalReference
            && string.IsNullOrWhiteSpace(context.BusinessApprovalReference))
            return Decision(InsuranceClaimDecisionDimension.PaymentAuthority,
                InsuranceClaimDecisionOutcome.Reject, "PaymentBusinessApprovalMissing");
        if (string.IsNullOrWhiteSpace(context.ClaimStatus)
            || !policy.PaymentEligibleClaimStatuses.Contains(context.ClaimStatus,
                StringComparer.OrdinalIgnoreCase))
            return Decision(InsuranceClaimDecisionDimension.PaymentAuthority,
                InsuranceClaimDecisionOutcome.Reject, "ClaimStatusNotPaymentEligible");
        var authority = Authority(InsuranceClaimDecisionDimension.PaymentAuthority,
            context.RequestedPayment, context.PaymentAuthority,
            policy.RequirePaymentWithinAuthority, policy.AllowedCurrencies,
            "PaymentWithinAuthority", "PaymentAuthorityReviewRequired");
        if (authority.Outcome != InsuranceClaimDecisionOutcome.Proceed) return authority;
        if (policy.MaximumAutomaticPaymentAmount is { } maximum
            && context.RequestedPayment.Amount > maximum)
            return new(InsuranceClaimDecisionDimension.PaymentAuthority,
                InsuranceClaimDecisionOutcome.ManualReview, "AutomaticPaymentLimitExceeded",
                context.RequestedPayment.Amount, maximum);
        return authority;
    }

    private static InsuranceClaimDimensionDecision Decision(
        InsuranceClaimDecisionDimension dimension, InsuranceClaimDecisionOutcome outcome,
        string code) => new(dimension, outcome, code, null, null);
}
