using System.Text.Json;

namespace Contentverse.Modules.Configuration.Tests;

public sealed class InsuranceClaimDecisionAndConnectorTests
{
    [Fact]
    public void Policy_validator_requires_governance_reference_for_automatic_rejection()
    {
        var command = new SaveInsuranceClaimDecisionPolicyCommand(
            Guid.NewGuid(), "tenant-a", "claims.standard", "Standard claims", null,
            Policy() with
            {
                AutomaticallyRejectHighConfidenceDuplicates = true,
                AutomaticRejectionApprovalReference = null
            }, null, "claims-admin");

        var errors = InsuranceClaimDecisionPolicyValidator.Validate(command);

        Assert.Contains(errors, error => error.Contains(
            "governance approval reference", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Decision_engine_proceeds_only_when_every_dimension_is_clear()
    {
        var result = InsuranceClaimDecisionEngine.Evaluate(Policy(), Context());

        Assert.Equal(InsuranceClaimDecisionOutcome.Proceed, result.Outcome);
        Assert.Equal(Enum.GetValues<InsuranceClaimDecisionDimension>().Length,
            result.Dimensions.Count);
        Assert.All(result.Dimensions, decision =>
            Assert.Equal(InsuranceClaimDecisionOutcome.Proceed, decision.Outcome));
    }

    [Fact]
    public void Missing_coverage_evidence_routes_to_manual_review_without_guessing()
    {
        var result = InsuranceClaimDecisionEngine.Evaluate(
            Policy(), Context() with { CoverageConfirmed = null });

        Assert.Equal(InsuranceClaimDecisionOutcome.ManualReview, result.Outcome);
        var coverage = Assert.Single(result.Dimensions,
            value => value.Dimension == InsuranceClaimDecisionDimension.Coverage);
        Assert.Equal("CoverageEvidenceMissing", coverage.DecisionCode);
    }

    [Fact]
    public void Governed_high_confidence_duplicate_can_reject_the_claim()
    {
        var policy = Policy() with
        {
            AutomaticallyRejectHighConfidenceDuplicates = true,
            AutomaticRejectionApprovalReference = "governance:claims-board:2026-08"
        };
        var result = InsuranceClaimDecisionEngine.Evaluate(
            policy, Context() with { HighestDuplicateScore = 96m });

        Assert.Equal(InsuranceClaimDecisionOutcome.Reject, result.Outcome);
        var duplicate = Assert.Single(result.Dimensions,
            value => value.Dimension == InsuranceClaimDecisionDimension.Duplicate);
        Assert.Equal("DuplicateRejected", duplicate.DecisionCode);
    }

    [Fact]
    public void Payment_instruction_fails_closed_without_business_approval()
    {
        var result = InsuranceClaimDecisionEngine.Evaluate(Policy(), Context() with
        {
            RequestedPayment = new InsuranceMoney(500m, "USD"),
            PaymentAuthority = new InsuranceMoney(1_000m, "USD"),
            ClaimStatus = "Approved",
            BusinessApprovalReference = null
        });

        Assert.Equal(InsuranceClaimDecisionOutcome.Reject, result.Outcome);
        var payment = Assert.Single(result.Dimensions,
            value => value.Dimension == InsuranceClaimDecisionDimension.PaymentAuthority);
        Assert.Equal("PaymentBusinessApprovalMissing", payment.DecisionCode);
    }

    [Fact]
    public void Context_hash_is_deterministic_and_value_sensitive()
    {
        var context = Context();

        var first = InsuranceClaimDecisionEngine.ContextSha256(context);
        var second = InsuranceClaimDecisionEngine.ContextSha256(context with { });
        var changed = InsuranceClaimDecisionEngine.ContextSha256(
            context with { FraudRiskScore = context.FraudRiskScore + 1m });

        Assert.Equal(64, first.Length);
        Assert.Equal(first, second);
        Assert.NotEqual(first, changed);
    }

    [Fact]
    public async Task Reference_adapter_passes_every_canonical_operation_and_replay_contract()
    {
        var adapterId = Guid.NewGuid();
        var now = new DateTimeOffset(2026, 8, 24, 12, 0, 0, TimeSpan.Zero);
        var runner = new InsuranceConnectorConformanceRunner();

        foreach (var operation in InsuranceConnectorContract.OperationCodes)
        {
            var request = InsuranceConnectorConformanceRunner.RequestFor(operation, adapterId);
            Assert.True(InsuranceConnectorConformanceRunner.ValidateRuntimeRequest(
                operation, request, out var failureCode), failureCode);
        }

        var evidence = await runner.RunAsync(new ReferenceInsuranceSandboxAdapter(adapterId), now);

        Assert.Equal(InsuranceConnectorContract.ContractVersion, evidence.ContractVersion);
        Assert.Equal(InsuranceConnectorContract.ConformanceSuiteVersion,
            evidence.ConformanceSuiteVersion);
        Assert.Equal(InsuranceConnectorContract.OperationCodes.Count,
            evidence.PassedOperations.Count);
        Assert.All(evidence.Scenarios, scenario =>
        {
            Assert.True(scenario.SchemaValid);
            Assert.True(scenario.IdempotencyVerified);
            Assert.True(scenario.SensitiveOutputAbsent);
            Assert.True(scenario.Passed);
            Assert.Null(scenario.FailureCode);
        });
    }

    [Fact]
    public async Task Reference_adapter_attestation_is_bound_to_connector_identity_and_connection_version()
    {
        var adapterId = Guid.NewGuid();
        var adapter = new ReferenceInsuranceSandboxAdapter(adapterId,
            ReferenceInsuranceSandboxSettings.ConnectorSubject, 42);

        var evidence = await new InsuranceConnectorConformanceRunner().RunAsync(
            adapter, new DateTimeOffset(2026, 9, 1, 12, 0, 0, TimeSpan.Zero));

        Assert.Equal(ReferenceInsuranceSandboxSettings.ConnectorSubject,
            evidence.ConnectorSubject);
        Assert.Equal(42, evidence.ConnectionVersion);
        Assert.Equal(ReferenceInsuranceSandboxSettings.AdapterCode, evidence.AdapterCode);
    }

    [Fact]
    public async Task Reference_adapter_preserves_claim_and_payment_correlation_across_a_complete_chain()
    {
        var adapter = new ReferenceInsuranceSandboxAdapter(Guid.NewGuid());
        var workflowInstanceId = Guid.NewGuid();
        var documentId = Guid.NewGuid();
        var json = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        var createRequest = JsonSerializer.SerializeToElement(new InsuranceClaimCreateRequest(
            "claim-chain-1", workflowInstanceId, documentId, "policy-100",
            new DateOnly(2026, 9, 1), "Property", "US-IL",
            new Dictionary<string, string> { ["description"] = "Synthetic acceptance claim" },
            []), json);

        var created = await adapter.ExecuteAsync(
            InsuranceConnectorContract.CreateClaim, createRequest);
        Assert.True(InsuranceConnectorConformanceRunner.ValidateRuntimeCorrelation(
            InsuranceConnectorContract.CreateClaim, createRequest, created, out var createFailure),
            createFailure);
        var replay = await adapter.ExecuteAsync(
            InsuranceConnectorContract.CreateClaim, createRequest);
        Assert.Equal(created.GetProperty("claimId").GetString(),
            replay.GetProperty("claimId").GetString());
        var claimId = created.GetProperty("claimId").GetString()!;

        var financialRequest = JsonSerializer.SerializeToElement(
            new InsuranceClaimFinancialsRequest(claimId), json);
        var financials = await adapter.ExecuteAsync(
            InsuranceConnectorContract.GetClaimFinancials, financialRequest);
        Assert.True(InsuranceConnectorConformanceRunner.ValidateRuntimeCorrelation(
            InsuranceConnectorContract.GetClaimFinancials, financialRequest, financials,
            out var financialFailure), financialFailure);

        var statusRequest = JsonSerializer.SerializeToElement(
            new InsuranceClaimStatusUpdateRequest("claim-status-chain-1", workflowInstanceId,
                claimId, "Open", "Approved", "approval-chain-1", null), json);
        var status = await adapter.ExecuteAsync(
            InsuranceConnectorContract.UpdateClaimStatus, statusRequest);
        Assert.True(InsuranceConnectorConformanceRunner.ValidateRuntimeCorrelation(
            InsuranceConnectorContract.UpdateClaimStatus, statusRequest, status,
            out var statusFailure), statusFailure);
        Assert.Equal("Approved", status.GetProperty("status").GetString());

        var paymentRequest = JsonSerializer.SerializeToElement(
            new InsuranceApprovedPaymentInstructionRequest("payment-chain-1",
                workflowInstanceId, claimId, "approval-chain-1", new(325m, "USD"),
                "payee-chain-1", "Electronic", null), json);
        var payment = await adapter.ExecuteAsync(
            InsuranceConnectorContract.SubmitApprovedPaymentInstruction, paymentRequest);
        var paymentId = payment.GetProperty("paymentId").GetString()!;
        var paymentStatusRequest = JsonSerializer.SerializeToElement(
            new InsurancePaymentStatusRequest(claimId, paymentId), json);
        var paymentStatus = await adapter.ExecuteAsync(
            InsuranceConnectorContract.GetPaymentStatus, paymentStatusRequest);
        Assert.True(InsuranceConnectorConformanceRunner.ValidateRuntimeCorrelation(
            InsuranceConnectorContract.GetPaymentStatus, paymentStatusRequest, paymentStatus,
            out var paymentFailure), paymentFailure);
        Assert.Equal(325m, paymentStatus.GetProperty("amount").GetProperty("amount").GetDecimal());
        Assert.Equal("USD", paymentStatus.GetProperty("amount").GetProperty("currency").GetString());
    }

    [Fact]
    public void Runtime_response_rejects_sensitive_output_and_mismatched_correlation()
    {
        using var sensitiveDocument = JsonDocument.Parse("""
            {"claimId":"claim-100","claimNumber":"CLM-100","status":"Open",
             "duplicate":false,"updatedAt":"2026-08-24T12:00:00Z",
             "accessToken":"must-not-cross-the-boundary"}
            """);
        Assert.False(InsuranceConnectorConformanceRunner.ValidateRuntimeResponse(
            InsuranceConnectorContract.CreateClaim, sensitiveDocument.RootElement,
            out var sensitiveFailure));
        Assert.Equal("InsuranceSensitiveOutputDetected", sensitiveFailure);

        var request = InsuranceConnectorConformanceRunner.RequestFor(
            InsuranceConnectorContract.GetClaimFinancials);
        using var responseDocument = JsonDocument.Parse("""
            {"claimId":"different-claim","totalReserve":{"amount":10000,"currency":"USD"},
             "totalPaid":{"amount":2500,"currency":"USD"},
             "outstandingReserve":{"amount":7500,"currency":"USD"},
             "asOf":"2026-08-24T12:00:00Z"}
            """);
        Assert.True(InsuranceConnectorConformanceRunner.ValidateRuntimeResponse(
            InsuranceConnectorContract.GetClaimFinancials, responseDocument.RootElement,
            out var responseFailure), responseFailure);
        Assert.False(InsuranceConnectorConformanceRunner.ValidateRuntimeCorrelation(
            InsuranceConnectorContract.GetClaimFinancials, request,
            responseDocument.RootElement, out var correlationFailure));
        Assert.Equal("InsuranceResponseCorrelationInvalid", correlationFailure);
    }

    [Fact]
    public void Adapter_manifest_requires_a_dedicated_identity_and_every_core_operation()
    {
        var command = new SaveInsuranceConnectorAdapterCommand(
            Guid.NewGuid(), "tenant-a", Guid.NewGuid(), "carrier.claims", "1.0.0",
            "Carrier claims sandbox", "admin-user", [InsuranceConnectorContract.FindPolicy],
            null, "admin-user");

        var errors = InsuranceConnectorCertificationValidator.Validate(command);

        Assert.Contains(errors, error => error.Contains(
            "separate from the administrator", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, error => error.Contains(
            "every core claims operation", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Financial_activation_requires_current_certification_and_separate_business_approval()
    {
        var now = new DateTimeOffset(2026, 8, 24, 12, 0, 0, TimeSpan.Zero);
        var operations = InsuranceConnectorContract.OperationCodes.OrderBy(value => value).ToArray();
        var adapter = new InsuranceConnectorAdapter(
            Guid.NewGuid(), "tenant-a", Guid.NewGuid(), "carrier.claims", "1.0.0",
            InsuranceConnectorContract.ContractVersion, "Carrier claims sandbox",
            "service:carrier-claims", InsuranceConnectorCertificationStatus.Certified,
            operations, operations, InsuranceConnectorContract.ConformanceSuiteVersion,
            new string('a', 64), new string('s', 64), "insurance-conformance-key",
            "claims-admin", now.AddDays(-1), now.AddMonths(6), 7, false, null, null, null,
            3, "claims-admin", "claims-admin", now.AddDays(-2), now.AddDays(-1));
        var command = new ActivateInsuranceConnectorAdapterCommand(
            adapter.AdapterId, adapter.TenantId, true, null, adapter.Version, "claims-admin");

        var missingApproval = InsuranceConnectorCertificationValidator.Validate(
            command, adapter, now);
        var approved = InsuranceConnectorCertificationValidator.Validate(
            command with { BusinessApprovalReference = "carrier:CAB-2026-081" }, adapter, now);
        var expired = InsuranceConnectorCertificationValidator.Validate(
            command with { BusinessApprovalReference = "carrier:CAB-2026-081" },
            adapter with { CertificationExpiresAt = now }, now);

        Assert.Contains(missingApproval, error => error.Contains(
            "separate customer business approval", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(approved);
        Assert.Contains(expired, error => error.Contains("expired", StringComparison.OrdinalIgnoreCase));
    }

    private static InsuranceClaimDecisionPolicyDefinition Policy() => new(
        RequirePolicyInForce: true,
        RequireCoverageConfirmation: true,
        DuplicateReviewScore: 70m,
        DuplicateRejectScore: 90m,
        FraudReviewScore: 60m,
        FraudRejectScore: 85m,
        AutomaticallyRejectHighConfidenceDuplicates: false,
        AutomaticallyRejectHighFraudRisk: false,
        RequireReserveWithinAuthority: true,
        RequirePaymentWithinAuthority: true,
        MaximumAutomaticPaymentAmount: 10_000m,
        AllowedCurrencies: ["USD", "CAD"],
        PaymentEligibleClaimStatuses: ["Approved", "PaymentAuthorized"],
        RequirePaymentBusinessApprovalReference: true,
        AutomaticRejectionApprovalReference: null);

    private static InsuranceClaimDecisionContext Context() => new(
        ClaimId: "claim-100",
        DocumentId: Guid.Parse("11111111-1111-1111-1111-111111111111"),
        WorkflowInstanceId: Guid.Parse("22222222-2222-2222-2222-222222222222"),
        PolicyInForce: true,
        CoverageConfirmed: true,
        HighestDuplicateScore: 10m,
        FraudRiskScore: 15m,
        RequestedReserve: null,
        ReserveAuthority: null,
        RequestedPayment: null,
        PaymentAuthority: null,
        ClaimStatus: "Open",
        BusinessApprovalReference: null);
}
