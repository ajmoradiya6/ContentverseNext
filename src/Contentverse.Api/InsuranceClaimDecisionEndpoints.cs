using Contentverse.Api.Infrastructure;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.Identity;
using Contentverse.Modules.Tenancy;

namespace Contentverse.Api;

internal static class InsuranceClaimDecisionEndpoints
{
    public static void MapInsuranceClaimDecisionEndpoints(
        this WebApplication app, IConfiguration configuration)
    {
        var group = app.MapGroup("/admin/integrations/insurance-claim-decisions")
            .RequireAuthorizationIfKeycloak(configuration);

        group.MapGet("/policies", async (ITenantContextAccessor tenant,
            IIdentityResolver identity, IInsuranceClaimDecisionRepository repository,
            CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            return admin.User is null ? admin.Error! : Results.Ok(await repository.ListPoliciesAsync(
                tenant.Current.TenantId, ct));
        });

        group.MapPut("/policies/{policyId:guid}/draft", async (Guid policyId,
            SavePolicyRequest request, ITenantContextAccessor tenant, IIdentityResolver identity,
            IInsuranceClaimDecisionRepository repository, CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            if (request.Definition is null)
                return Results.BadRequest(new { error = "InsuranceDecisionPolicyInvalid",
                    errors = new[] { "Policy definition is required." } });
            var command = new SaveInsuranceClaimDecisionPolicyCommand(policyId,
                tenant.Current.TenantId, request.PolicyCode, request.Name, request.Description,
                request.Definition, request.ExpectedVersion, admin.User.UserId);
            var errors = InsuranceClaimDecisionPolicyValidator.Validate(command);
            if (errors.Count > 0) return Results.BadRequest(new { error = "InsuranceDecisionPolicyInvalid", errors });
            try
            {
                return Results.Ok(await repository.SaveDraftAsync(command, ct));
            }
            catch (IntegrationConnectionConcurrencyException)
            {
                return PolicyConflict();
            }
        });

        group.MapGet("/policies/{policyId:guid}/events", async (Guid policyId,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IInsuranceClaimDecisionRepository repository, CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            if (await repository.FindPolicyAsync(tenant.Current.TenantId, policyId, ct) is null)
                return Results.NotFound();
            return Results.Ok(await repository.ListPolicyEventsAsync(
                tenant.Current.TenantId, policyId, ct));
        });

        group.MapPost("/policies/{policyId:guid}/activate", async (Guid policyId,
            PolicyLifecycleRequest request, ITenantContextAccessor tenant, IIdentityResolver identity,
            IInsuranceClaimDecisionRepository repository, CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            var policy = await repository.FindPolicyAsync(tenant.Current.TenantId, policyId, ct);
            if (policy is null) return Results.NotFound();
            var validation = InsuranceClaimDecisionPolicyValidator.Validate(new(policy.PolicyId,
                policy.TenantId, policy.PolicyCode, policy.Name, policy.Description,
                policy.Definition, policy.Version, admin.User.UserId));
            if (validation.Count > 0)
                return Results.BadRequest(new { error = "InsuranceDecisionPolicyInvalid", errors = validation });
            try
            {
                return Results.Ok(await repository.ActivateAsync(tenant.Current.TenantId,
                    policyId, request.ExpectedVersion, admin.User.UserId, ct));
            }
            catch (IntegrationConnectionConcurrencyException)
            {
                return PolicyConflict();
            }
        });

        group.MapPost("/policies/{policyId:guid}/archive", async (Guid policyId,
            PolicyLifecycleRequest request, ITenantContextAccessor tenant, IIdentityResolver identity,
            IInsuranceClaimDecisionRepository repository, CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            try
            {
                return Results.Ok(await repository.ArchiveAsync(tenant.Current.TenantId,
                    policyId, request.ExpectedVersion, admin.User.UserId, ct));
            }
            catch (IntegrationConnectionConcurrencyException)
            {
                return PolicyConflict();
            }
        });

        group.MapPost("/evaluate", async (EvaluateRequest request,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IInsuranceClaimDecisionRepository repository, CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            if (admin.User is null) return admin.Error!;
            if (request.Context is null)
                return Results.BadRequest(new { error = "InsuranceDecisionContextInvalid",
                    errors = new[] { "Decision context is required." } });
            var errors = ValidateContext(request.PolicyCode, request.Context);
            if (errors.Count > 0)
                return Results.BadRequest(new { error = "InsuranceDecisionContextInvalid", errors });
            var policy = await repository.FindActivePolicyAsync(
                tenant.Current.TenantId, request.PolicyCode, ct);
            if (policy is null)
                return Results.Conflict(new { error = "InsuranceDecisionPolicyNotActive" });
            var evaluated = InsuranceClaimDecisionEngine.Evaluate(policy.Definition, request.Context);
            try
            {
                var decision = await repository.RecordDecisionAsync(new(Guid.NewGuid(),
                    tenant.Current.TenantId, policy, request.Context, evaluated.Outcome,
                    evaluated.Dimensions, admin.User.UserId), ct);
                return Results.Ok(decision);
            }
            catch (IntegrationConnectionConcurrencyException)
            {
                return Results.Conflict(new
                {
                    error = "InsuranceDecisionEvaluationConflict",
                    message = "The active insurance decision policy changed during evaluation. Retry with the current policy."
                });
            }
        });

        group.MapGet("/decisions", async (Guid? documentId, int? limit,
            ITenantContextAccessor tenant, IIdentityResolver identity,
            IInsuranceClaimDecisionRepository repository, CancellationToken ct) =>
        {
            var admin = await SaasAdministrationEndpoints.ResolveTenantAdminAsync(tenant, identity, ct);
            return admin.User is null ? admin.Error! : Results.Ok(await repository.ListDecisionsAsync(
                tenant.Current.TenantId, documentId, Math.Clamp(limit ?? 50, 1, 200), ct));
        });
    }

    private static IReadOnlyList<string> ValidateContext(
        string policyCode, InsuranceClaimDecisionContext context)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(policyCode) || policyCode.Length > 80)
            errors.Add("Policy code is required.");
        if (context.ClaimId?.Length > 200) errors.Add("Claim identifier is too long.");
        Score(context.HighestDuplicateScore, "Duplicate", errors);
        Score(context.FraudRiskScore, "Fraud risk", errors);
        Money(context.RequestedReserve, "Requested reserve", errors);
        Money(context.ReserveAuthority, "Reserve authority", errors);
        Money(context.RequestedPayment, "Requested payment", errors);
        Money(context.PaymentAuthority, "Payment authority", errors);
        if (context.ClaimStatus?.Length > 80) errors.Add("Claim status is too long.");
        if (context.BusinessApprovalReference?.Length > 200)
            errors.Add("Business approval reference is too long.");
        return errors;
    }

    private static IResult PolicyConflict() => Results.Conflict(new
    {
        error = "InsuranceDecisionPolicyConflict",
        message = "The insurance decision policy changed or is no longer eligible for this operation. Refresh and retry."
    });

    private static void Score(decimal? value, string label, List<string> errors)
    {
        if (value is < 0 or > 100) errors.Add($"{label} score must be between 0 and 100.");
    }

    private static void Money(InsuranceMoney? value, string label, List<string> errors)
    {
        if (value is null) return;
        if (value.Amount is < 0 or > 1_000_000_000m || value.Currency is null
            || value.Currency.Length != 3
            || value.Currency.Any(character => character is < 'A' or > 'Z'))
            errors.Add($"{label} must use a non-negative bounded amount and uppercase ISO currency.");
    }

    internal sealed record SavePolicyRequest(string PolicyCode, string Name, string? Description,
        InsuranceClaimDecisionPolicyDefinition? Definition, long? ExpectedVersion);
    internal sealed record PolicyLifecycleRequest(long ExpectedVersion);
    internal sealed record EvaluateRequest(string PolicyCode, InsuranceClaimDecisionContext? Context);
}
