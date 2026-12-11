using System.Text.Json;

namespace Contentverse.Modules.Configuration;

/// <summary>
/// Describes the Contentverse-owned synthetic insurance connector. This provider is intended for
/// demonstrations, development, and acceptance testing only; it never represents a customer's
/// system of record and never performs a real financial action.
/// </summary>
public static class ReferenceInsuranceSandboxSettings
{
    public const string ProviderCode = "insurance-reference-sandbox";
    public const string AdapterCode = "contentverse.reference";
    public const string AdapterVersion = "1.0.0";
    public const string ConnectorSubject = "service:contentverse-reference-insurance-sandbox";
    public const string EndpointUri = "https://reference-insurance-sandbox.invalid";
    public const string SyntheticApprovalReference = "REFERENCE-SANDBOX-SYNTHETIC-ONLY";

    public static JsonElement CreateWorkflowSettings() => JsonSerializer.SerializeToElement(new
    {
        syntheticDataOnly = true,
        workflowOperations = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            [InsuranceConnectorContract.FindPolicy] = Operation("/v1/policies/find",
                reductions:
                [
                    ReductionWithEmpty("insurance_policy_id", "/policies", "policyId", "SingleOrDefault", null),
                    Reduction("insurance_policy_match_count", "/policies", null, "Count")
                ]),
            [InsuranceConnectorContract.ValidatePolicyCoverage] = Operation("/v1/policies/coverage/validate",
                mappings: new Dictionary<string, string>
                {
                    ["/policyInForce"] = "insurance_policy_in_force"
                },
                reductions:
                [
                    ReductionWithEmpty("insurance_coverage_confirmed", "/decisions", "covered", "All", false),
                    Reduction("insurance_coverage_limit", "/decisions", "/limit/amount", "Minimum"),
                    Reduction("insurance_deductible", "/decisions", "/deductible/amount", "Maximum"),
                    ReductionWithEmpty("insurance_coverage_limit_currency", "/decisions", "/limit/currency", "SingleDistinct", null),
                    ReductionWithEmpty("insurance_deductible_currency", "/decisions", "/deductible/currency", "SingleDistinct", null)
                ]),
            [InsuranceConnectorContract.FindDuplicateClaims] = Operation("/v1/claims/duplicates/find",
                reductions:
                [
                    ReductionWithEmpty("insurance_duplicate_score", "/candidates", "matchScore", "Maximum", 0)
                ]),
            [InsuranceConnectorContract.GetClaimFinancials] = Operation("/v1/claims/financials/get",
                mappings: new Dictionary<string, string>
                {
                    ["/incurred/amount"] = "insurance_incurred_amount",
                    ["/paid/amount"] = "insurance_previously_paid_amount",
                    ["/outstandingReserve/amount"] = "insurance_outstanding_reserve",
                    ["/paid/currency"] = "insurance_financial_currency"
                }),
            [InsuranceConnectorContract.CreateClaim] = Operation("/v1/claims/create",
                mappings: new Dictionary<string, string>
                {
                    ["/claimId"] = "insurance_claim_id",
                    ["/claimNumber"] = "insurance_claim_number",
                    ["/status"] = "insurance_claim_status"
                }),
            [InsuranceConnectorContract.UpdateClaimStatus] = Operation("/v1/claims/status/update",
                mappings: new Dictionary<string, string>
                {
                    ["/status"] = "insurance_claim_status"
                }),
            [InsuranceConnectorContract.SubmitApprovedPaymentInstruction] = Operation("/v1/payments/approved/submit",
                mappings: new Dictionary<string, string>
                {
                    ["/paymentId"] = "insurance_payment_id",
                    ["/status"] = "insurance_payment_status"
                }),
            [InsuranceConnectorContract.GetPaymentStatus] = Operation("/v1/payments/status/get",
                mappings: new Dictionary<string, string>
                {
                    ["/status"] = "insurance_payment_status",
                    ["/amount/amount"] = "insurance_confirmed_payment_amount",
                    ["/amount/currency"] = "insurance_confirmed_payment_currency"
                })
        }
    });

    private static object Operation(
        string path,
        IReadOnlyDictionary<string, string>? mappings = null,
        IReadOnlyList<object>? reductions = null)
    {
        var operation = new Dictionary<string, object?>
        {
            ["method"] = "POST",
            ["path"] = path,
            ["credentialMode"] = "None",
            ["deliveryMode"] = "Synchronous",
            ["requireJsonResponse"] = true,
            ["allowSensitiveFieldMappings"] = true,
            ["responseFieldMappings"] = mappings ?? new Dictionary<string, string>()
        };
        if (reductions is { Count: > 0 })
            operation["responseFieldReductions"] = reductions;
        return operation;
    }

    private static object Reduction(
        string targetFieldKey,
        string arrayPath,
        string? valuePath,
        string reductionOperator) => new
        {
            targetFieldKey,
            arrayPath,
            valuePath,
            @operator = reductionOperator
        };

    private static object ReductionWithEmpty(
        string targetFieldKey,
        string arrayPath,
        string? valuePath,
        string reductionOperator,
        object? emptyValue) => new
        {
            targetFieldKey,
            arrayPath,
            valuePath,
            @operator = reductionOperator,
            emptyValue
        };
}
