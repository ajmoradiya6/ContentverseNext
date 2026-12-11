using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Contentverse.Modules.DocumentTypes;
using Contentverse.Modules.Workflows;

namespace Contentverse.Modules.Marketplace;

public sealed class FirstPartyMarketplacePackCatalog : IMarketplacePackCatalog
{
    private readonly IReadOnlyList<MarketplacePackDefinition> allVersions;
    private readonly IReadOnlyList<MarketplacePackDefinition> packs;

    public FirstPartyMarketplacePackCatalog()
    {
        allVersions =
        [
            BuildInsuranceClaimsPack("1.0.0", false),
            BuildInsuranceClaimsPack("1.1.0", true),
            BuildInsuranceClaimsPackV12("1.2.0", false, false),
            BuildInsuranceClaimsPackV12("1.2.1", true, false),
            BuildInsuranceClaimsPackV12("1.2.2", true, true, false),
            BuildInsuranceClaimsPackV12("1.2.3", true, true, true),
            BuildInsuranceClaimsPackV12("1.2.4", true, true, true, true),
            BuildInsuranceClaimsPackV12("1.2.5", true, true, true, true, true),
            BuildInsuranceClaimsPackV12("1.3.0", true, true, true, true, true, true),
            BuildCommonIndustryPack("transportation-operations", "Transportation Operations",
                MarketplacePackCategory.Transportation, "delivery-document", "Delivery Document",
                "delivery-review", "Delivery document review", "delivery-document-review",
                "collect-documents", "Collect and validate delivery documents",
                "Collect or correct the delivery documents", "Are the delivery documents accepted?",
                [
                    Field("shipment_reference", "Shipment reference", DocumentMetadataFieldType.Text, required: true, searchable: true),
                    Field("carrier_name", "Carrier", DocumentMetadataFieldType.Text, required: true, searchable: true),
                    Field("delivery_date", "Delivery date", DocumentMetadataFieldType.Date),
                    Field("delivery_status", "Delivery status", DocumentMetadataFieldType.Select, options: ["Pending", "Delivered", "Exception"])
                ]),
            BuildCommonIndustryPack("accounts-payable", "Accounts Payable",
                MarketplacePackCategory.Finance, "supplier-invoice", "Supplier Invoice",
                "invoice-approval", "Invoice review and approval", "supplier-invoice-approval",
                "multi-person-approval", "Review and approve an invoice",
                "Review the invoice and request corrections", "Is the invoice approved for payment?",
                [
                    Field("invoice_number", "Invoice number", DocumentMetadataFieldType.Text, required: true, searchable: true),
                    Field("supplier_name", "Supplier", DocumentMetadataFieldType.Text, required: true, searchable: true),
                    Field("invoice_amount", "Invoice amount", DocumentMetadataFieldType.Currency, required: true),
                    Field("invoice_due_date", "Due date", DocumentMetadataFieldType.Date)
                ]),
            BuildCommonIndustryPack("contract-management", "Contract Management",
                MarketplacePackCategory.Legal, "business-contract", "Business Contract",
                "contract-review", "Contract review and correction", "business-contract-review",
                "review-correct", "Review and correct contract terms",
                "Review the contract and request changes", "Are the contract terms accepted?",
                [
                    Field("contract_reference", "Contract reference", DocumentMetadataFieldType.Text, required: true, searchable: true),
                    Field("counterparty_name", "Counterparty", DocumentMetadataFieldType.Text, required: true, searchable: true),
                    Field("effective_date", "Effective date", DocumentMetadataFieldType.Date),
                    Field("expiration_date", "Expiration date", DocumentMetadataFieldType.Date)
                ]),
            BuildCommonIndustryPack("employee-onboarding", "Employee Onboarding",
                MarketplacePackCategory.HumanResources, "employee-onboarding-record", "Employee Onboarding Record",
                "onboarding-information", "Employee onboarding information", "employee-onboarding-information",
                "collect-information", "Collect and validate onboarding information",
                "Collect missing employee information", "Is the onboarding information complete?",
                [
                    Field("employee_name", "Employee name", DocumentMetadataFieldType.Text, required: true, searchable: true),
                    Field("employee_email", "Employee email", DocumentMetadataFieldType.Email, required: true, sensitive: true),
                    Field("start_date", "Start date", DocumentMetadataFieldType.Date, required: true),
                    Field("department", "Department", DocumentMetadataFieldType.Text, searchable: true)
                ])
        ];
        foreach (var pack in allVersions) MarketplacePackValidator.EnsureValid(pack);
        packs = allVersions.GroupBy(value => value.PackCode, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderByDescending(value => ParseVersion(value.Version)).First())
            .OrderBy(value => value.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public IReadOnlyList<MarketplacePackDefinition> List() => packs;

    public MarketplacePackDefinition? Find(string packCode, string? version = null) =>
        (version is null ? packs : allVersions).FirstOrDefault(value =>
            string.Equals(value.PackCode, packCode, StringComparison.OrdinalIgnoreCase)
            && (version is null || string.Equals(value.Version, version, StringComparison.Ordinal)));

    private static MarketplacePackDefinition BuildCommonIndustryPack(
        string packCode,
        string packName,
        MarketplacePackCategory category,
        string documentTypeKey,
        string documentTypeName,
        string workflowTemplateKey,
        string workflowName,
        string workflowCode,
        string blockType,
        string blockName,
        string taskName,
        string completionQuestion,
        IReadOnlyList<MarketplaceDocumentFieldTemplate> fields)
    {
        var start = CommonNode(packCode, workflowTemplateKey, "start", $"When a {documentTypeName.ToLowerInvariant()} is created",
            WorkflowNodeType.Start, 40, 220,
            ("triggerMode", "Automatic"), ("triggerEvent", "DocumentCreated"));
        var repeat = CommonNode(packCode, workflowTemplateKey, "repeat-until-accepted", completionQuestion,
            WorkflowNodeType.RepeatUntil, 280, 220);
        var action = CommonNode(packCode, workflowTemplateKey, "complete-action", taskName,
            WorkflowNodeType.HumanTask, 280, 420,
            ("assignmentMode", "Initiator"), ("assignmentSlotKey", "action-owner"),
            ("completionRule", "AnyOne"), ("dueDuration", "P2D"));
        var review = CommonNode(packCode, workflowTemplateKey, "review-action", "Review and decide",
            WorkflowNodeType.Approval, 540, 420,
            ("assignmentMode", "Initiator"), ("assignmentSlotKey", "reviewer"),
            ("completionRule", "AnyOne"), ("rejectionRule", "AnyRejects"), ("dueDuration", "P2D"));
        var complete = CommonNode(packCode, workflowTemplateKey, "complete", "Workflow complete",
            WorkflowNodeType.End, 760, 120, ("finalOutcome", "Completed"));
        var attention = CommonNode(packCode, workflowTemplateKey, "needs-attention", "Resolve deadline or repeat limit",
            WorkflowNodeType.HumanTask, 760, 330,
            ("assignmentMode", "Initiator"), ("assignmentSlotKey", "exception-owner"),
            ("completionRule", "AnyOne"), ("dueDuration", "P1D"));
        var attentionEnd = CommonNode(packCode, workflowTemplateKey, "attention-complete", "Human resolution recorded",
            WorkflowNodeType.End, 1010, 330, ("finalOutcome", "Completed"));
        repeat = repeat with
        {
            Configuration = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["successCondition"] = """{"version":1,"logic":"And","rules":[{"field":"task.outcome","operator":"Equals","value":"Approved"}],"groups":[]}""",
                ["maximumIterations"] = "3",
                ["overallDeadline"] = "P7D",
                ["delayBetweenIterations"] = "P1D",
                ["reminderInterval"] = "P1D",
                ["maximumReminders"] = "2",
                ["repeatTargetNodeId"] = action.NodeId.ToString(),
                ["idempotencyPolicy"] = "PerIteration"
            }
        };
        var edges = new WorkflowEdgeDefinition[]
        {
            CommonEdge(packCode, workflowTemplateKey, start, repeat),
            CommonEdge(packCode, workflowTemplateKey, repeat, action, "Repeat"),
            CommonEdge(packCode, workflowTemplateKey, action, review),
            CommonEdge(packCode, workflowTemplateKey, review, repeat, "Approved"),
            CommonEdge(packCode, workflowTemplateKey, review, repeat, "Rejected"),
            CommonEdge(packCode, workflowTemplateKey, repeat, complete, "Satisfied"),
            CommonEdge(packCode, workflowTemplateKey, repeat, attention, "LimitReached"),
            CommonEdge(packCode, workflowTemplateKey, repeat, attention, "TimedOut"),
            CommonEdge(packCode, workflowTemplateKey, repeat, attention, "NeedsAttention"),
            CommonEdge(packCode, workflowTemplateKey, attention, attentionEnd)
        };
        var block = new WorkflowBlockInstance(
            StableGuid($"{packCode}:{workflowTemplateKey}:block:{blockType}"), blockType, 1, blockName,
            [repeat.NodeId, action.NodeId, review.NodeId], repeat.NodeId, [repeat.NodeId],
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["summary"] = $"{taskName}. Repeat up to 3 times within 7 days, then assign unresolved work for human attention.",
                ["maximumIterations"] = "3", ["overallDeadline"] = "P7D",
                ["reminderInterval"] = "P1D", ["maximumReminders"] = "2",
                ["successRoute"] = "Workflow complete", ["limitReachedRoute"] = "Human attention",
                ["timeoutRoute"] = "Human attention", ["failureRoute"] = "Human attention"
            });
        var graph = new WorkflowGraphDefinition(
            [start, repeat, action, review, complete, attention, attentionEnd], edges)
        {
            Authoring = new(WorkflowAuthoringContractVersions.Current, [], [block], new Dictionary<string, string>())
        };
        var documentType = new MarketplaceDocumentTypeTemplate(documentTypeKey, $"marketplace_{documentTypeKey.Replace('-', '_')}",
            documentTypeName, $"Tenant-owned {documentTypeName.ToLowerInvariant()} definition installed by the {packName} pack.",
            "file-text", true, fields);
        var workflow = new MarketplaceWorkflowTemplate(workflowTemplateKey, workflowName,
            $"A common bounded review cycle for {packName.ToLowerInvariant()} that remains fully editable in the Workflow Designer.",
            workflowCode, documentTypeKey, graph);
        var pack = new MarketplacePackDefinition(packCode, "1.0.0", packName,
            $"An editable {packName.ToLowerInvariant()} starting point built entirely from common Workflow capabilities.",
            "Contentverse", category, "1.3.0", string.Empty, [documentType], [workflow], [], [], [])
        {
            AssignmentSlots =
            [
                new("action-owner", "Perform the work", $"Choose who will {taskName.ToLowerInvariant()}.", true),
                new("reviewer", "Review and approve", "Choose who accepts the completed work or requests another attempt.", true),
                new("exception-owner", "Resolve limits and deadlines", "Choose who handles work that cannot finish automatically.", true)
            ]
        };
        return pack with { ManifestSha256 = ManifestSha256(pack) };
    }

    private static MarketplacePackDefinition BuildInsuranceClaimsPack(string version, bool governedPreflight)
    {
        var pack = new MarketplacePackDefinition(
            "insurance-claims",
            version,
            "Insurance Claims",
            governedPreflight
                ? "Claim-intake templates with policy, coverage, duplicate, evidence, assessment, and claim-system automation for multiple lines of business."
                : "Editable claim-intake, evidence, assessment, and claim-system automation templates for multiple lines of business.",
            "Contentverse",
            MarketplacePackCategory.Insurance,
            "1.3.0",
            string.Empty,
            [ClaimDocumentType()],
            [
                ClaimWorkflow("auto-claim", "Auto claim automation", "auto-claim-automation",
                    "Collect vehicle damage evidence, complete adjuster review, and create the governed insurer claim.",
                    "vehicle_damage_photos", "Vehicle damage photographs", "auto-damage-standard", "P2D", governedPreflight),
                ClaimWorkflow("property-claim", "Home and property claim automation", "property-claim-automation",
                    "Collect property damage evidence, complete adjuster review, and create the governed insurer claim.",
                    "property_damage_evidence", "Property damage evidence", "property-damage-standard", "P3D", governedPreflight),
                ClaimWorkflow("cargo-claim", "Cargo claim automation", "cargo-claim-automation",
                    "Collect shipment and cargo-loss evidence, complete review, and create the governed insurer claim.",
                    "cargo_loss_evidence", "Cargo loss evidence", "cargo-loss-standard", "P2D", governedPreflight),
                ClaimWorkflow("general-claim", "General claim automation", "general-claim-automation",
                    "A configurable claim intake, evidence, assessment, and claim-creation starting point.",
                    "claim_supporting_evidence", "Claim supporting evidence", "claim-evidence-standard", "P2D", governedPreflight)
            ],
            [
                new("claims-system", "Claims system",
                    "The governed insurer connection used for policy, coverage, duplicate, claim, and status operations.", true,
                    ["insurance.policy.find", "insurance.policy.coverage.validate",
                     "insurance.claim.duplicates.find", "insurance.claim.create",
                     "insurance.claim.status.update"]),
                new("signature-provider", "Signature provider",
                    "The provider-neutral signing connection used by claim decision documents.", false, [])
            ],
            [
                new("adjuster", "Adjuster", "Users allowed to assess and approve the claim.", true),
                new("claim-supervisor", "Claim supervisor", "Users responsible for escalations and exceptions.", true)
            ],
            []);

        return pack with { ManifestSha256 = ManifestSha256(pack) };
    }

    private static MarketplacePackDefinition BuildInsuranceClaimsPackV12(
        string version,
        bool deterministicPayableAmount,
        bool requireConnectedOutputs,
        bool requireCanonicalOutputBindings = false,
        bool financialReconciliation = false,
        bool outcomeCommunications = false,
        bool simplifiedBlocks = false)
    {
        IReadOnlyList<MarketplaceRoleSlot> roleSlots = simplifiedBlocks
            ? []
            :
            [
                new("adjuster", "Adjuster", "Users who review evidence exceptions and claim decisions.", true),
                new("claim-supervisor", "Claim supervisor", "Users responsible for escalations and rejected exceptions.", true),
                new("payment-approver", "Payment approver", "Users authorized to approve irreversible payment submission.", true)
            ];
        var pack = new MarketplacePackDefinition(
            "insurance-claims",
            version,
            "Insurance Claims",
            simplifiedBlocks
                ? "Simplified editable claim automations with one expandable evidence-collection block, stable user/group assignments, governed decisions, payment authorization, and connected-system synchronization."
                : outcomeCommunications
                ? "Complete editable claim automations with authoritative financial reconciliation, governed claimant outcome communication, evidence correction, decisions, payment authorization, and connected-system synchronization."
                : financialReconciliation
                ? "Complete editable claim automations with authoritative claim-financial reconciliation, currency-safe payable calculations, evidence correction, governed decisions, generation, signature, payment authorization, and connected-system synchronization."
                : deterministicPayableAmount
                ? "Complete editable claim automations with deterministic payable calculations, policy and coverage checks, evidence correction, governed decisions, generation, signature, payment authorization, and claim-system synchronization."
                : "Complete editable claim automations with policy and coverage checks, evidence correction, governed decisions, document generation, signature, payment authorization, and claim-system synchronization.",
            "Contentverse",
            MarketplacePackCategory.Insurance,
            "1.3.0",
            string.Empty,
            [CompleteClaimDocumentType(financialReconciliation)],
            [
                CompleteClaimWorkflow("auto-claim", "Auto claim automation", "auto-claim-automation",
                    "Vehicle damage photographs", "vehicle_damage_photos", "insurance-auto-damage",
                    "Repair estimate", "repair_estimate", "insurance-auto-estimate", "5000", deterministicPayableAmount, financialReconciliation, outcomeCommunications, simplifiedBlocks),
                CompleteClaimWorkflow("property-claim", "Home and property claim automation", "property-claim-automation",
                    "Property damage evidence", "property_damage_evidence", "insurance-property-damage",
                    "Repair or replacement estimate", "property_repair_estimate", "insurance-property-estimate", "7500", deterministicPayableAmount, financialReconciliation, outcomeCommunications, simplifiedBlocks),
                CompleteClaimWorkflow("cargo-claim", "Cargo claim automation", "cargo-claim-automation",
                    "Cargo loss evidence", "cargo_loss_evidence", "insurance-cargo-loss",
                    "Shipping and value documentation", "cargo_shipping_documents", "insurance-cargo-documents", "10000", deterministicPayableAmount, financialReconciliation, outcomeCommunications, simplifiedBlocks),
                CompleteClaimWorkflow("general-claim", "General claim automation", "general-claim-automation",
                    "Loss evidence", "claim_loss_evidence", "insurance-general-loss",
                    "Supporting estimate", "claim_supporting_estimate", "insurance-general-estimate", "5000", deterministicPayableAmount, financialReconciliation, outcomeCommunications, simplifiedBlocks)
            ],
            [
                new MarketplaceConnectionSlot("claims-system", "Claims system",
                    "The certified insurer connection used for policy, coverage, duplicate, claim, payment, and status operations.", true,
                    ["insurance.policy.find", "insurance.policy.coverage.validate",
                     "insurance.claim.duplicates.find", "insurance.claim.create",
                     ..(financialReconciliation ? ["insurance.claim.financials.get"] : Array.Empty<string>()),
                     "insurance.payment.approved.submit", "insurance.payment.status.get",
                     "insurance.claim.status.update"])
                {
                    RequiredOutputMappings = requireConnectedOutputs
                        ? CompleteClaimOutputRequirements(requireCanonicalOutputBindings, financialReconciliation)
                        : []
                },
                new("signature-provider", "Signature provider",
                    "The active DocuSign or Adobe Acrobat Sign connection used for decision letters.", true, [])
            ],
            roleSlots,
            [
                new("decision-letter-template", "Decision letter template",
                    "A tenant-owned governed PDF generation template for the claim decision letter.", true,
                    MarketplaceResourceKind.GenerationTemplate)
            ])
        {
            NotificationTemplates = outcomeCommunications ? CompleteClaimNotificationTemplates() : [],
            AssignmentSlots = simplifiedBlocks
                ?
                [
                    new("adjuster", "Review evidence and assess claims", "Choose who reviews document exceptions and claim decisions.", true),
                    new("claim-supervisor", "Resolve automation exceptions", "Choose who handles deadlines, failures, and unresolved work.", true),
                    new("payment-approver", "Approve claim payments", "Choose who authorizes irreversible payment submission.", true)
                ]
                : []
        };

        return pack with { ManifestSha256 = ManifestSha256(pack) };
    }

    private static IReadOnlyList<MarketplaceNotificationTemplate> CompleteClaimNotificationTemplates() =>
    [
        new("insurance-claim-approved-v1", "Insurance claim approved outcome",
            "Claim update: {documentName}",
            "Your claim workflow \"{workflowName}\" has completed its approved path.\n\nDocument: {documentName}\n\nPlease contact your insurer if you have questions about this outcome.",
            "PlainText"),
        new("insurance-claim-not-approved-v1", "Insurance claim not approved outcome",
            "Claim decision update: {documentName}",
            "Your claim workflow \"{workflowName}\" has completed without approval.\n\nDocument: {documentName}\n\nPlease contact your insurer for the decision details and any available next steps.",
            "PlainText")
    ];

    private static IReadOnlyList<MarketplaceConnectionOutputRequirement> CompleteClaimOutputRequirements(
        bool requireCanonicalBindings,
        bool financialReconciliation = false)
    {
        MarketplaceConnectionOutputRequirement Requirement(
            string operation, string field, string description,
            MarketplaceOutputBindingRequirement binding) =>
            new(operation, field, description)
            {
                RequiredBinding = requireCanonicalBindings ? binding : null
            };
        MarketplaceOutputBindingRequirement Direct(string path) =>
            new(MarketplaceOutputBindingKind.Direct, path, null, null, null);
        MarketplaceOutputBindingRequirement Reduction(
            string arrayPath, string? valuePath, string operation, string? emptyValueJson = null) =>
            new(MarketplaceOutputBindingKind.Reduction, arrayPath, valuePath, operation, emptyValueJson);

        return
        [
            Requirement("insurance.policy.find", "insurance_policy_id",
                "Map the exact single policy system ID.",
                Reduction("/policies", "policyId", "SingleOrDefault", "null")),
            Requirement("insurance.policy.find", "insurance_policy_match_count",
                "Map the policy-result count used for ambiguity routing.",
                Reduction("/policies", null, "Count")),
            Requirement("insurance.policy.coverage.validate", "insurance_policy_in_force",
                "Map the authoritative policy in-force result.", Direct("/policyInForce")),
            Requirement("insurance.policy.coverage.validate", "insurance_coverage_confirmed",
                "Map the authoritative aggregate coverage result.",
                Reduction("/decisions", "covered", "All", "false")),
            Requirement("insurance.policy.coverage.validate", "insurance_coverage_limit",
                requireCanonicalBindings
                    ? "Map the conservative authoritative coverage-limit amount."
                    : "Map the authoritative coverage-limit amount.",
                Reduction("/decisions", "/limit/amount", "Minimum")),
            Requirement("insurance.policy.coverage.validate", "insurance_deductible",
                requireCanonicalBindings
                    ? "Map the conservative authoritative deductible amount."
                    : "Map the authoritative deductible amount.",
                Reduction("/decisions", "/deductible/amount", "Maximum")),
            Requirement("insurance.claim.duplicates.find", "insurance_duplicate_score",
                "Map the maximum duplicate-candidate score, using zero for an empty result.",
                Reduction("/candidates", "matchScore", "Maximum", "0")),
            Requirement("insurance.claim.create", "insurance_claim_id",
                "Map the created claim system ID required by later actions.", Direct("/claimId")),
            Requirement("insurance.claim.create", "insurance_claim_number",
                "Map the created claim number for search and correspondence.", Direct("/claimNumber")),
            Requirement("insurance.claim.create", "insurance_claim_status",
                "Map the created claim status.", Direct("/status")),
            .. FinancialOutputRequirements(financialReconciliation, Requirement, Direct, Reduction),
            Requirement("insurance.payment.approved.submit", "insurance_payment_id",
                "Map the idempotently submitted payment ID.", Direct("/paymentId")),
            Requirement("insurance.payment.approved.submit", "insurance_payment_status",
                "Map the initial payment status.", Direct("/status")),
            Requirement("insurance.payment.status.get", "insurance_payment_status",
                "Map the reconciled payment status.", Direct("/status")),
            .. PaymentReconciliationOutputRequirements(financialReconciliation, Requirement, Direct),
            Requirement("insurance.claim.status.update", "insurance_claim_status",
                "Map the synchronized final claim status.", Direct("/status"))
        ];
    }

    private static IReadOnlyList<MarketplaceConnectionOutputRequirement> FinancialOutputRequirements(
        bool enabled,
        Func<string, string, string, MarketplaceOutputBindingRequirement, MarketplaceConnectionOutputRequirement> requirement,
        Func<string, MarketplaceOutputBindingRequirement> direct,
        Func<string, string?, string, string?, MarketplaceOutputBindingRequirement> reduction) => enabled
            ?
            [
                requirement("insurance.policy.coverage.validate", "insurance_coverage_limit_currency",
                    "Map the single authoritative currency used by all non-null coverage limits.",
                    reduction("/decisions", "/limit/currency", "SingleDistinct", "null")),
                requirement("insurance.policy.coverage.validate", "insurance_deductible_currency",
                    "Map the single authoritative currency used by all non-null deductibles.",
                    reduction("/decisions", "/deductible/currency", "SingleDistinct", "null")),
                requirement("insurance.claim.financials.get", "insurance_incurred_amount",
                    "Map the authoritative total incurred amount.", direct("/incurred/amount")),
                requirement("insurance.claim.financials.get", "insurance_previously_paid_amount",
                    "Map the authoritative amount already paid.", direct("/paid/amount")),
                requirement("insurance.claim.financials.get", "insurance_outstanding_reserve",
                    "Map the authoritative outstanding reserve.", direct("/outstandingReserve/amount")),
                requirement("insurance.claim.financials.get", "insurance_financial_currency",
                    "Map the authoritative claim-financial currency.", direct("/paid/currency"))
            ]
            : [];

    private static IReadOnlyList<MarketplaceConnectionOutputRequirement> PaymentReconciliationOutputRequirements(
        bool enabled,
        Func<string, string, string, MarketplaceOutputBindingRequirement, MarketplaceConnectionOutputRequirement> requirement,
        Func<string, MarketplaceOutputBindingRequirement> direct) => enabled
            ?
            [
                requirement("insurance.payment.status.get", "insurance_confirmed_payment_amount",
                    "Map the amount returned by payment reconciliation.", direct("/amount/amount")),
                requirement("insurance.payment.status.get", "insurance_confirmed_payment_currency",
                    "Map the currency returned by payment reconciliation.", direct("/amount/currency"))
            ]
            : [];

    private static MarketplaceDocumentTypeTemplate CompleteClaimDocumentType(
        bool financialReconciliation = false) => new(
        "claim-document-complete",
        "marketplace-insurance-claim-v2",
        "Insurance Claim (complete automation)",
        "A complete insurer-neutral claim record for evidence, governed decisions, payment authorization, and connected-system synchronization.",
        "shield-check",
        true,
        [
            Field("insurance_claim_number", "Claim number", DocumentMetadataFieldType.Text, searchable: true),
            Field("insurance_claim_id", "Claim system ID", DocumentMetadataFieldType.Text, searchable: true),
            Field("insurance_claim_type", "Claim type", DocumentMetadataFieldType.Select, required: true,
                options: ["Auto", "Property", "Cargo", "General"]),
            Field("insurance_policy_number", "Policy number", DocumentMetadataFieldType.Text, required: true, searchable: true),
            Field("insurance_policy_id", "Policy system ID", DocumentMetadataFieldType.Text, searchable: true),
            Field("insurance_policy_match_count", "Policy match count", DocumentMetadataFieldType.Number),
            Field("insurance_insured_external_id", "Insured external ID", DocumentMetadataFieldType.Text, sensitive: true),
            Field("insurance_claimant_external_id", "Claimant external ID", DocumentMetadataFieldType.Text, sensitive: true),
            Field("insurance_loss_date", "Loss date", DocumentMetadataFieldType.Date, required: true, searchable: true),
            Field("insurance_loss_type", "Loss type", DocumentMetadataFieldType.Text, required: true, searchable: true),
            Field("insurance_jurisdiction", "Jurisdiction", DocumentMetadataFieldType.Text, searchable: true),
            Field("insurance_policy_in_force", "Policy in force", DocumentMetadataFieldType.Checkbox),
            Field("insurance_coverage_confirmed", "Coverage confirmed", DocumentMetadataFieldType.Checkbox),
            Field("insurance_coverage_limit", "Coverage limit", DocumentMetadataFieldType.Currency, sensitive: true),
            Field("insurance_deductible", "Deductible", DocumentMetadataFieldType.Currency, sensitive: true),
            Field("insurance_duplicate_score", "Duplicate score", DocumentMetadataFieldType.Number),
            Field("insurance_fraud_risk_score", "Fraud risk score", DocumentMetadataFieldType.Number, sensitive: true),
            Field("insurance_submitted_amount", "Submitted amount", DocumentMetadataFieldType.Currency, required: true, sensitive: true),
            Field("insurance_requested_reserve", "Requested reserve", DocumentMetadataFieldType.Currency, sensitive: true),
            Field("insurance_reserve_authority", "Reserve authority", DocumentMetadataFieldType.Currency, sensitive: true),
            Field("insurance_requested_payment", "Approved payment amount", DocumentMetadataFieldType.Currency, sensitive: true),
            Field("insurance_payment_authority", "Payment authority", DocumentMetadataFieldType.Currency, sensitive: true),
            Field("insurance_currency", "Currency", DocumentMetadataFieldType.Text, required: true),
            Field("insurance_payee_external_id", "Payee external ID", DocumentMetadataFieldType.Text, sensitive: true),
            Field("insurance_payment_method_code", "Payment method code", DocumentMetadataFieldType.Text, sensitive: true),
            Field("insurance_payment_id", "Payment ID", DocumentMetadataFieldType.Text, sensitive: true),
            Field("insurance_payment_status", "Payment status", DocumentMetadataFieldType.Text, searchable: true),
            Field("insurance_claim_status", "Claim status", DocumentMetadataFieldType.Text, searchable: true),
            Field("insurance_target_claim_status", "Target claim status", DocumentMetadataFieldType.Text),
            Field("insurance_business_approval_reference", "Business approval reference", DocumentMetadataFieldType.Text, sensitive: true),
            .. FinancialReconciliationFields(financialReconciliation)
        ]);

    private static IReadOnlyList<MarketplaceDocumentFieldTemplate> FinancialReconciliationFields(bool enabled) => enabled
        ?
        [
            Field("insurance_coverage_limit_currency", "Coverage-limit currency", DocumentMetadataFieldType.Text),
            Field("insurance_deductible_currency", "Deductible currency", DocumentMetadataFieldType.Text),
            Field("insurance_incurred_amount", "Incurred amount", DocumentMetadataFieldType.Currency, sensitive: true),
            Field("insurance_previously_paid_amount", "Previously paid amount", DocumentMetadataFieldType.Currency, sensitive: true),
            Field("insurance_outstanding_reserve", "Outstanding reserve", DocumentMetadataFieldType.Currency, sensitive: true),
            Field("insurance_financial_currency", "Claim-financial currency", DocumentMetadataFieldType.Text),
            Field("insurance_confirmed_payment_amount", "Reconciled payment amount", DocumentMetadataFieldType.Currency, sensitive: true),
            Field("insurance_confirmed_payment_currency", "Reconciled payment currency", DocumentMetadataFieldType.Text)
        ]
        : [];

    private static MarketplaceDocumentTypeTemplate ClaimDocumentType() => new(
        "claim-document",
        "marketplace-insurance-claim",
        "Insurance Claim",
        "A configurable claim record shared by the Insurance Claims Marketplace templates.",
        "shield-check",
        true,
        [
            Field("insurance_claim_number", "Claim number", DocumentMetadataFieldType.Text, searchable: true),
            Field("insurance_claim_id", "Claim system ID", DocumentMetadataFieldType.Text, searchable: true),
            Field("insurance_claim_type", "Claim type", DocumentMetadataFieldType.Select, required: true,
                options: ["Auto", "Property", "Cargo", "General"]),
            Field("insurance_policy_number", "Policy number", DocumentMetadataFieldType.Text, required: true, searchable: true),
            Field("insurance_policy_id", "Policy system ID", DocumentMetadataFieldType.Text, searchable: true),
            Field("insurance_policy_match_count", "Policy match count", DocumentMetadataFieldType.Number),
            Field("insurance_loss_date", "Loss date", DocumentMetadataFieldType.Date, required: true, searchable: true),
            Field("insurance_loss_type", "Loss type", DocumentMetadataFieldType.Text, required: true, searchable: true),
            Field("insurance_jurisdiction", "Jurisdiction", DocumentMetadataFieldType.Text, searchable: true),
            Field("insurance_policy_in_force", "Policy in force", DocumentMetadataFieldType.Checkbox),
            Field("insurance_coverage_confirmed", "Coverage confirmed", DocumentMetadataFieldType.Checkbox),
            Field("insurance_duplicate_score", "Duplicate score", DocumentMetadataFieldType.Number),
            Field("insurance_fraud_risk_score", "Fraud risk score", DocumentMetadataFieldType.Number, sensitive: true),
            Field("insurance_requested_reserve", "Requested reserve", DocumentMetadataFieldType.Currency, sensitive: true),
            Field("insurance_reserve_authority", "Reserve authority", DocumentMetadataFieldType.Currency, sensitive: true),
            Field("insurance_currency", "Currency", DocumentMetadataFieldType.Text),
            Field("insurance_claim_status", "Claim status", DocumentMetadataFieldType.Text, searchable: true),
            Field("insurance_target_claim_status", "Target claim status", DocumentMetadataFieldType.Text),
            Field("insurance_business_approval_reference", "Business approval reference", DocumentMetadataFieldType.Text, sensitive: true)
        ]);

    private static MarketplaceDocumentFieldTemplate Field(
        string key,
        string label,
        DocumentMetadataFieldType type,
        bool required = false,
        bool searchable = false,
        bool sensitive = false,
        IReadOnlyList<string>? options = null) =>
        new(key, label, type, required, searchable, sensitive, options ?? []);

    private static MarketplaceWorkflowTemplate CompleteClaimWorkflow(
        string templateKey,
        string name,
        string workflowCode,
        string primaryEvidenceLabel,
        string primaryEvidenceCode,
        string primaryProfile,
        string secondaryEvidenceLabel,
        string secondaryEvidenceCode,
        string secondaryProfile,
        string automaticThreshold,
        bool deterministicPayableAmount,
        bool financialReconciliation = false,
        bool outcomeCommunications = false,
        bool simplifiedBlocks = false)
    {
        var start = Node(templateKey, "start", "Start", WorkflowNodeType.Start, 40, 280,
            ("triggerMode", "Automatic"), ("triggerEvent", "DocumentCreated"));
        var claimant = Node(templateKey, "resolve-claimant", "Resolve claimant", WorkflowNodeType.ResolveParticipant, 250, 280,
            ("participantRoleCode", "claimant"), ("resolutionSource", "Api"));
        var policy = InsuranceAction(templateKey, "find-policy", "Find matching policy", 470, 280,
            "insurance.policy.find",
            ("policyNumberFieldKey", "insurance_policy_number"),
            ("lossDateFieldKey", "insurance_loss_date"),
            ("insuredExternalIdFieldKey", "insurance_insured_external_id"),
            ("claimantExternalIdFieldKey", "insurance_claimant_external_id"));
        var onePolicy = Node(templateKey, "require-one-policy", "Require one policy match", WorkflowNodeType.Decision, 700, 280);
        var coverage = InsuranceAction(templateKey, "validate-coverage", "Validate policy coverage", 930, 280,
            "insurance.policy.coverage.validate",
            ("policyIdFieldKey", "insurance_policy_id"), ("lossDateFieldKey", "insurance_loss_date"),
            ("lossTypeFieldKey", "insurance_loss_type"), ("jurisdictionFieldKey", "insurance_jurisdiction"));
        var duplicates = InsuranceAction(templateKey, "find-duplicates", "Check duplicate claims", 1160, 280,
            "insurance.claim.duplicates.find",
            ("policyIdFieldKey", "insurance_policy_id"), ("lossDateFieldKey", "insurance_loss_date"),
            ("lossTypeFieldKey", "insurance_loss_type"), ("jurisdictionFieldKey", "insurance_jurisdiction"));

        var primaryRequirement = EvidenceRequirement(templateKey, "primary-requirement", primaryEvidenceLabel,
            primaryEvidenceCode, primaryProfile, 1390, 160);
        var secondaryRequirement = EvidenceRequirement(templateKey, "secondary-requirement", secondaryEvidenceLabel,
            secondaryEvidenceCode, secondaryProfile, 1390, 400);
        var primaryRequest = EvidenceRequest(templateKey, "request-primary", $"Request {primaryEvidenceLabel.ToLowerInvariant()}",
            primaryEvidenceCode, 1640, 130);
        var primaryProcessing = Node(templateKey, "process-primary", $"Process {primaryEvidenceLabel.ToLowerInvariant()}",
            WorkflowNodeType.OcrClassificationExtraction, 1880, 70, ("processingProfileKey", primaryProfile));
        var primaryValidation = Node(templateKey, "validate-primary", $"Validate {primaryEvidenceLabel.ToLowerInvariant()}",
            WorkflowNodeType.ValidateEvidence, 2110, 130,
            ("requirementCode", primaryEvidenceCode), ("validationPolicyKey", primaryProfile));
        var primaryCorrection = EvidenceCorrection(templateKey, "correct-primary", $"Correct {primaryEvidenceLabel.ToLowerInvariant()}",
            primaryEvidenceCode, 2340, 30);
        var primaryRevalidation = Node(templateKey, "revalidate-primary", $"Revalidate {primaryEvidenceLabel.ToLowerInvariant()}",
            WorkflowNodeType.ValidateEvidence, 2570, 30,
            ("requirementCode", primaryEvidenceCode), ("validationPolicyKey", primaryProfile));
        var primaryReview = Approval(templateKey, "review-primary", $"Review {primaryEvidenceLabel.ToLowerInvariant()}",
            "adjuster", 2460, 210, "P1D");

        var secondaryRequest = EvidenceRequest(templateKey, "request-secondary", $"Request {secondaryEvidenceLabel.ToLowerInvariant()}",
            secondaryEvidenceCode, 2810, 390);
        var secondaryProcessing = Node(templateKey, "process-secondary", $"Process {secondaryEvidenceLabel.ToLowerInvariant()}",
            WorkflowNodeType.OcrClassificationExtraction, 3040, 460, ("processingProfileKey", secondaryProfile));
        var secondaryValidation = Node(templateKey, "validate-secondary", $"Validate {secondaryEvidenceLabel.ToLowerInvariant()}",
            WorkflowNodeType.ValidateEvidence, 3270, 390,
            ("requirementCode", secondaryEvidenceCode), ("validationPolicyKey", secondaryProfile));
        var secondaryCorrection = EvidenceCorrection(templateKey, "correct-secondary", $"Correct {secondaryEvidenceLabel.ToLowerInvariant()}",
            secondaryEvidenceCode, 3500, 500);
        var secondaryRevalidation = Node(templateKey, "revalidate-secondary", $"Revalidate {secondaryEvidenceLabel.ToLowerInvariant()}",
            WorkflowNodeType.ValidateEvidence, 3730, 500,
            ("requirementCode", secondaryEvidenceCode), ("validationPolicyKey", secondaryProfile));
        var secondaryReview = Approval(templateKey, "review-secondary", $"Review {secondaryEvidenceLabel.ToLowerInvariant()}",
            "adjuster", 3620, 310, "P1D");

        var evidenceGate = Node(templateKey, "all-evidence-accepted", "All evidence accepted",
            WorkflowNodeType.WaitForEvidence, 3970, 280,
            ("gateRuleJson", $"{{\"requirementCodes\":[\"{primaryEvidenceCode}\",\"{secondaryEvidenceCode}\"],\"allRequiredAccepted\":true}}"));
        var payableReviewFields = new List<object>
        {
            new { fieldKey = "insurance_submitted_amount", visible = true, required = true, editable = true },
            new { fieldKey = "insurance_coverage_limit", visible = true, required = true, editable = true },
            new { fieldKey = "insurance_deductible", visible = true, required = true, editable = true }
        };
        if (financialReconciliation)
        {
            payableReviewFields.Add(new { fieldKey = "insurance_currency", visible = true, required = true, editable = true });
            payableReviewFields.Add(new { fieldKey = "insurance_coverage_limit_currency", visible = true, required = true, editable = false });
            payableReviewFields.Add(new { fieldKey = "insurance_deductible_currency", visible = true, required = true, editable = false });
        }
        var calculationReady = Node(templateKey, "payable-inputs-ready", "Check payable inputs",
            WorkflowNodeType.Decision, 4200, 280);
        var financialInputsReview = Approval(templateKey, "review-payable-inputs", "Review payable inputs",
            "adjuster", 4430, 400, "P1D",
            ("fieldPoliciesJson", JsonSerializer.Serialize(payableReviewFields)));
        var calculatePayable = Node(templateKey, "calculate-payable", "Calculate payable amount",
            WorkflowNodeType.SetMetadata, 4660, 280,
            ("fieldKey", "insurance_requested_payment"),
            ("fieldExpressionJson", JsonSerializer.Serialize(new
            {
                @operator = "Maximum",
                operands = new object[]
                {
                    new { value = 0 },
                    new
                    {
                        @operator = "Subtract",
                        operands = new object[]
                        {
                            new
                            {
                                @operator = "Minimum",
                                operands = new object[]
                                {
                                    new { field = "insurance_submitted_amount" },
                                    new { field = "insurance_coverage_limit" }
                                }
                            },
                            new { field = "insurance_deductible" }
                        }
                    }
                }
            })));
        var downstreamOffset = deterministicPayableAmount ? 690m : 0m;
        var claimDecision = Node(templateKey, "claim-decision", "Evaluate claim rules", WorkflowNodeType.Decision, 4200 + downstreamOffset, 280);
        var assessment = Approval(templateKey, "adjuster-assessment", "Adjuster assessment", "adjuster", 4430 + downstreamOffset, 400, "P2D",
            ("fieldPoliciesJson", JsonSerializer.Serialize(new object[]
            {
                new { fieldKey = "insurance_requested_payment", visible = true, required = true, editable = true },
                new { fieldKey = "insurance_requested_reserve", visible = true, required = false, editable = true }
            })));
        var createClaim = InsuranceAction(templateKey, "create-claim", "Create insurer claim", 4660 + downstreamOffset, 200,
            "insurance.claim.create",
            ("policyIdFieldKey", "insurance_policy_id"), ("lossDateFieldKey", "insurance_loss_date"),
            ("lossTypeFieldKey", "insurance_loss_type"), ("jurisdictionFieldKey", "insurance_jurisdiction"));
        var claimFinancials = InsuranceAction(templateKey, "claim-financials", "Retrieve claim financials", 4890 + downstreamOffset, 200,
            "insurance.claim.financials.get", ("claimIdFieldKey", "insurance_claim_id"));
        var financialsReady = Node(templateKey, "financials-ready", "Verify claim financials",
            WorkflowNodeType.Decision, 5120 + downstreamOffset, 200);
        var reconcilePayable = Node(templateKey, "reconcile-payable", "Reconcile payable amount",
            WorkflowNodeType.SetMetadata, 5350 + downstreamOffset, 200,
            ("fieldKey", "insurance_requested_payment"),
            ("fieldExpressionJson", JsonSerializer.Serialize(new
            {
                @operator = "Maximum",
                operands = new object[]
                {
                    new { value = 0 },
                    new
                    {
                        @operator = "Minimum",
                        operands = new object[]
                        {
                            new { field = "insurance_requested_payment" },
                            new
                            {
                                @operator = "Subtract",
                                operands = new object[]
                                {
                                    new { field = "insurance_incurred_amount" },
                                    new { field = "insurance_previously_paid_amount" }
                                }
                            },
                            new { field = "insurance_outstanding_reserve" }
                        }
                    }
                }
            })));
        var postCreateOffset = financialReconciliation ? 690m : 0m;
        var generate = Node(templateKey, "generate-decision", "Generate decision letter", WorkflowNodeType.GenerateDocument,
            4890 + downstreamOffset + postCreateOffset, 200, ("templateId", "00000000-0000-0000-0000-000000000001"),
            ("resourceSlotKey", "decision-letter-template"), ("destination", "DecisionDocuments"),
            ("outputName", "Claim decision.pdf"), ("maximumAttempts", "5"));
        var signature = Node(templateKey, "claimant-signature", "Request claimant signature", WorkflowNodeType.RequestSignature,
            5120 + downstreamOffset + postCreateOffset, 200, ("participantRoleCode", "claimant"),
            ("providerConnectionId", "00000000-0000-0000-0000-000000000002"),
            ("connectionSlotKey", "signature-provider"), ("source", "GeneratedDocument"),
            ("sourceNodeKey", "generate-decision"), ("maximumAttempts", "5"));
        var paymentNeeded = Node(templateKey, "payment-needed", "Payment required", WorkflowNodeType.Decision, 5350 + downstreamOffset + postCreateOffset, 200);
        var paymentApproval = Approval(templateKey, "payment-approval", "Authorize claim payment", "payment-approver", 5580 + downstreamOffset + postCreateOffset, 80, "P1D",
            ("fieldPoliciesJson", JsonSerializer.Serialize(new object[]
            {
                new { fieldKey = "insurance_requested_payment", visible = true, required = true, editable = true },
                new { fieldKey = "insurance_currency", visible = true, required = true, editable = true },
                new { fieldKey = "insurance_payee_external_id", visible = true, required = true, editable = true },
                new { fieldKey = "insurance_payment_method_code", visible = true, required = true, editable = true },
                new { fieldKey = "insurance_business_approval_reference", visible = true, required = true, editable = true }
            })));
        var submitPayment = InsuranceAction(templateKey, "submit-payment", "Submit approved payment", 5810 + downstreamOffset + postCreateOffset, 80,
            "insurance.payment.approved.submit",
            ("claimIdFieldKey", "insurance_claim_id"),
            ("approvalReferenceFieldKey", "insurance_business_approval_reference"),
            ("amountFieldKey", "insurance_requested_payment"), ("currencyFieldKey", "insurance_currency"),
            ("payeeExternalIdFieldKey", "insurance_payee_external_id"),
            ("paymentMethodCodeFieldKey", "insurance_payment_method_code"));
        var paymentStatus = InsuranceAction(templateKey, "payment-status", "Confirm payment status", 6040 + downstreamOffset + postCreateOffset, 80,
            "insurance.payment.status.get", ("claimIdFieldKey", "insurance_claim_id"),
            ("paymentIdFieldKey", "insurance_payment_id"));
        var paymentReconciled = Node(templateKey, "payment-reconciled", "Verify payment reconciliation",
            WorkflowNodeType.Decision, 6270 + downstreamOffset + postCreateOffset, 80);
        var paymentVerificationOffset = financialReconciliation ? 230m : 0m;
        var closeStatus = Node(templateKey, "set-close-status", "Set target claim status", WorkflowNodeType.SetMetadata,
            6270 + downstreamOffset + postCreateOffset + paymentVerificationOffset, 200, ("fieldKey", "insurance_target_claim_status"), ("fieldValue", "Closed"));
        var synchronize = InsuranceAction(templateKey, "synchronize-status", "Synchronize claim status", 6500 + downstreamOffset + postCreateOffset + paymentVerificationOffset, 200,
            "insurance.claim.status.update", ("claimIdFieldKey", "insurance_claim_id"),
            ("currentStatusFieldKey", "insurance_claim_status"),
            ("targetStatusFieldKey", "insurance_target_claim_status"),
            ("approvalReferenceFieldKey", "insurance_business_approval_reference"));
        var approvedNotification = Node(templateKey, "notify-approved", "Notify claimant of approved outcome",
            WorkflowNodeType.SendEmail, 6730 + downstreamOffset + postCreateOffset + paymentVerificationOffset, 200,
            ("participantRoleCode", "claimant"), ("messageTemplateKey", "insurance-claim-approved-v1"));
        var rejectedNotification = Node(templateKey, "notify-not-approved", "Notify claimant of claim decision",
            WorkflowNodeType.SendEmail, 4890 + downstreamOffset, 520,
            ("participantRoleCode", "claimant"), ("messageTemplateKey", "insurance-claim-not-approved-v1"));
        var communicationOffset = outcomeCommunications ? 230m : 0m;
        var approved = Node(templateKey, "approved", "Claim completed", WorkflowNodeType.End, 6730 + downstreamOffset + postCreateOffset + paymentVerificationOffset + communicationOffset, 200,
            ("finalOutcome", "Approved"));
        var rejected = Node(templateKey, "rejected", "Claim rejected", WorkflowNodeType.End, 4890 + downstreamOffset + communicationOffset, 520,
            ("finalOutcome", "Rejected"));
        var attention = Node(templateKey, "needs-attention", "Resolve automation exception", WorkflowNodeType.HumanTask, 6500 + downstreamOffset + postCreateOffset + paymentVerificationOffset, 520,
            ("assignmentMode", "Role"), ("assigneeRole", "marketplace-claim-supervisor"),
            ("roleSlotKey", "claim-supervisor"), ("completionRule", "AnyOne"), ("dueDuration", "P1D"));
        var attentionEnd = Node(templateKey, "attention-complete", "Exception handled", WorkflowNodeType.End, 6730 + downstreamOffset + postCreateOffset + paymentVerificationOffset, 520,
            ("finalOutcome", "Rejected"));
        var approvedTarget = outcomeCommunications ? approvedNotification : approved;
        var rejectedTarget = outcomeCommunications ? rejectedNotification : rejected;

        var onePolicyCondition = Rules("And", ("metadata.insurance_policy_match_count", "Equals", "1"));
        var rejectCondition = Rules("Or",
            ("metadata.insurance_policy_in_force", "IsFalse", string.Empty),
            ("metadata.insurance_coverage_confirmed", "IsFalse", string.Empty));
        var automaticCondition = Rules("And",
            ("metadata.insurance_policy_in_force", "IsTrue", string.Empty),
            ("metadata.insurance_coverage_confirmed", "IsTrue", string.Empty),
            ("metadata.insurance_duplicate_score", "IsNotEmpty", string.Empty),
            ("metadata.insurance_duplicate_score", "LessThan", "0.75"),
            ("metadata.insurance_fraud_risk_score", "IsNotEmpty", string.Empty),
            ("metadata.insurance_fraud_risk_score", "LessThan", "0.50"),
            ("metadata.insurance_requested_payment", "IsNotEmpty", string.Empty),
            ("metadata.insurance_requested_payment", "LessThanOrEqual", automaticThreshold));
        var paymentCondition = Rules("And",
            ("metadata.insurance_requested_payment", "GreaterThan", "0"));
        var payableInputsCondition = financialReconciliation
            ? Rules("And",
                [
                    ("metadata.insurance_submitted_amount", "IsNotEmpty", string.Empty),
                    ("metadata.insurance_coverage_limit", "IsNotEmpty", string.Empty),
                    ("metadata.insurance_deductible", "IsNotEmpty", string.Empty),
                    ("metadata.insurance_currency", "IsNotEmpty", string.Empty),
                    ("metadata.insurance_coverage_limit_currency", "IsNotEmpty", string.Empty),
                    ("metadata.insurance_deductible_currency", "IsNotEmpty", string.Empty)
                ],
                [
                    ("metadata.insurance_currency", "Equals", "metadata.insurance_coverage_limit_currency"),
                    ("metadata.insurance_currency", "Equals", "metadata.insurance_deductible_currency")
                ])
            : Rules("And",
                ("metadata.insurance_submitted_amount", "IsNotEmpty", string.Empty),
                ("metadata.insurance_coverage_limit", "IsNotEmpty", string.Empty),
                ("metadata.insurance_deductible", "IsNotEmpty", string.Empty));
        var claimFinancialsCondition = Rules("And",
            [
                ("metadata.insurance_incurred_amount", "GreaterThanOrEqual", "0"),
                ("metadata.insurance_previously_paid_amount", "GreaterThanOrEqual", "0"),
                ("metadata.insurance_outstanding_reserve", "GreaterThanOrEqual", "0"),
                ("metadata.insurance_financial_currency", "IsNotEmpty", string.Empty)
            ],
            [("metadata.insurance_currency", "Equals", "metadata.insurance_financial_currency")]);
        var paymentReconciliationCondition = Rules("And",
            [
                ("metadata.insurance_payment_status", "In", "Completed,Settled,Paid,Succeeded"),
                ("metadata.insurance_confirmed_payment_amount", "IsNotEmpty", string.Empty),
                ("metadata.insurance_confirmed_payment_currency", "IsNotEmpty", string.Empty)
            ],
            [
                ("metadata.insurance_requested_payment", "Equals", "metadata.insurance_confirmed_payment_amount"),
                ("metadata.insurance_currency", "Equals", "metadata.insurance_confirmed_payment_currency")
            ]);

        WorkflowNodeDefinition[] payableNodes = deterministicPayableAmount
            ? [calculationReady, financialInputsReview, calculatePayable]
            : [];
        WorkflowEdgeDefinition[] payableEdges = deterministicPayableAmount
            ?
            [
                Edge(templateKey, evidenceGate, calculationReady, "Satisfied"),
                Edge(templateKey, calculationReady, calculatePayable, "Inputs ready", payableInputsCondition),
                Edge(templateKey, calculationReady, financialInputsReview, "Review inputs", "default"),
                Edge(templateKey, financialInputsReview, calculatePayable, "Approved"),
                Edge(templateKey, financialInputsReview, rejectedTarget, "Rejected"),
                Edge(templateKey, calculatePayable, claimDecision)
            ]
            : [Edge(templateKey, evidenceGate, claimDecision, "Satisfied")];
        WorkflowNodeDefinition[] financialNodes = financialReconciliation
            ? [claimFinancials, financialsReady, reconcilePayable, paymentReconciled]
            : [];
        WorkflowEdgeDefinition[] postCreateEdges = financialReconciliation
            ?
            [
                Edge(templateKey, createClaim, claimFinancials, "Succeeded"),
                Edge(templateKey, createClaim, attention, "default"),
                Edge(templateKey, claimFinancials, financialsReady, "Succeeded"),
                Edge(templateKey, claimFinancials, attention, "default"),
                Edge(templateKey, financialsReady, reconcilePayable, "Financials consistent", claimFinancialsCondition),
                Edge(templateKey, financialsReady, attention, "Needs attention", "default"),
                Edge(templateKey, reconcilePayable, generate)
            ]
            :
            [
                Edge(templateKey, createClaim, generate, "Succeeded"),
                Edge(templateKey, createClaim, attention, "default")
            ];
        WorkflowEdgeDefinition[] paymentStatusEdges = financialReconciliation
            ?
            [
                Edge(templateKey, paymentStatus, paymentReconciled, "Succeeded"),
                Edge(templateKey, paymentStatus, attention, "default"),
                Edge(templateKey, paymentReconciled, closeStatus, "Reconciled", paymentReconciliationCondition),
                Edge(templateKey, paymentReconciled, attention, "Needs attention", "default")
            ]
            :
            [
                Edge(templateKey, paymentStatus, closeStatus, "Succeeded"),
                Edge(templateKey, paymentStatus, attention, "default")
            ];
        WorkflowNodeDefinition[] notificationNodes = outcomeCommunications
            ? [approvedNotification, rejectedNotification]
            : [];
        WorkflowEdgeDefinition[] notificationEdges = outcomeCommunications
            ? [Edge(templateKey, approvedNotification, approved), Edge(templateKey, rejectedNotification, rejected)]
            : [];

        var template = new MarketplaceWorkflowTemplate(templateKey, name,
                outcomeCommunications
                ? "Complete editable claim automation with connected policy checks, evidence correction, authoritative financial reconciliation, payment verification, status synchronization, and governed claimant outcome communication."
                : financialReconciliation
                ? "Complete editable claim automation with connected policy checks, evidence correction, deterministic payable calculation, authoritative claim-financial reconciliation, currency gates, payment verification, and status synchronization."
                : deterministicPayableAmount
                ? "Complete editable claim automation with connected policy checks, two-item evidence and correction, deterministic payable calculation and exception routing, review, generation, signature, payment authorization, and status synchronization."
                : "Complete editable claim automation with connected policy checks, two-item evidence and correction, deterministic exception routing, review, generation, signature, payment authorization, and status synchronization.",
            workflowCode, "claim-document-complete",
            new(
                [start, claimant, policy, onePolicy, coverage, duplicates,
                 primaryRequirement, secondaryRequirement, primaryRequest, primaryProcessing,
                 primaryValidation, primaryCorrection, primaryRevalidation, primaryReview,
                 secondaryRequest, secondaryProcessing, secondaryValidation, secondaryCorrection,
                 secondaryRevalidation, secondaryReview, evidenceGate, .. payableNodes, claimDecision, assessment,
                  createClaim, .. financialNodes, generate, signature, paymentNeeded, paymentApproval, submitPayment,
                  paymentStatus, closeStatus, synchronize, .. notificationNodes, approved, rejected, attention, attentionEnd],
                [
                    Edge(templateKey, start, claimant), Edge(templateKey, claimant, policy),
                    Edge(templateKey, policy, onePolicy, "Succeeded"), Edge(templateKey, policy, attention, "default"),
                    Edge(templateKey, onePolicy, coverage, "One policy", onePolicyCondition),
                    Edge(templateKey, onePolicy, attention, "Needs attention", "default"),
                    Edge(templateKey, coverage, duplicates, "Succeeded"), Edge(templateKey, coverage, attention, "default"),
                    Edge(templateKey, duplicates, primaryRequirement, "Succeeded"), Edge(templateKey, duplicates, attention, "default"),
                    Edge(templateKey, primaryRequirement, secondaryRequirement), Edge(templateKey, secondaryRequirement, primaryRequest),
                    Edge(templateKey, primaryRequest, primaryProcessing, "Completed"), Edge(templateKey, primaryRequest, attention, "default"),
                    Edge(templateKey, primaryProcessing, primaryValidation),
                    Edge(templateKey, primaryValidation, secondaryRequest, "Accepted"),
                    Edge(templateKey, primaryValidation, primaryCorrection, "Rejected"),
                    Edge(templateKey, primaryValidation, primaryReview, "NeedsReview"),
                    Edge(templateKey, primaryValidation, attention, "default"),
                    Edge(templateKey, primaryCorrection, primaryRevalidation, "Completed"),
                    Edge(templateKey, primaryCorrection, attention, "default"),
                    Edge(templateKey, primaryRevalidation, secondaryRequest, "Accepted"),
                    Edge(templateKey, primaryRevalidation, attention, "Rejected"),
                    Edge(templateKey, primaryRevalidation, primaryReview, "NeedsReview"),
                    Edge(templateKey, primaryRevalidation, attention, "default"),
                    Edge(templateKey, primaryReview, secondaryRequest, "Approved"),
                    Edge(templateKey, primaryReview, attention, "Rejected"),
                    Edge(templateKey, secondaryRequest, secondaryProcessing, "Completed"),
                    Edge(templateKey, secondaryRequest, attention, "default"),
                    Edge(templateKey, secondaryProcessing, secondaryValidation),
                    Edge(templateKey, secondaryValidation, evidenceGate, "Accepted"),
                    Edge(templateKey, secondaryValidation, secondaryCorrection, "Rejected"),
                    Edge(templateKey, secondaryValidation, secondaryReview, "NeedsReview"),
                    Edge(templateKey, secondaryValidation, attention, "default"),
                    Edge(templateKey, secondaryCorrection, secondaryRevalidation, "Completed"),
                    Edge(templateKey, secondaryCorrection, attention, "default"),
                    Edge(templateKey, secondaryRevalidation, evidenceGate, "Accepted"),
                    Edge(templateKey, secondaryRevalidation, attention, "Rejected"),
                    Edge(templateKey, secondaryRevalidation, secondaryReview, "NeedsReview"),
                    Edge(templateKey, secondaryRevalidation, attention, "default"),
                    Edge(templateKey, secondaryReview, evidenceGate, "Approved"),
                    Edge(templateKey, secondaryReview, attention, "Rejected"),
                    .. payableEdges,
                    Edge(templateKey, claimDecision, rejectedTarget, "Reject", rejectCondition),
                    Edge(templateKey, claimDecision, createClaim, "Automatic", automaticCondition),
                    Edge(templateKey, claimDecision, assessment, "Manual review", "default"),
                    Edge(templateKey, assessment, createClaim, "Approved"), Edge(templateKey, assessment, rejectedTarget, "Rejected"),
                    .. postCreateEdges,
                    Edge(templateKey, generate, signature, "Succeeded"), Edge(templateKey, generate, attention, "default"),
                    Edge(templateKey, signature, paymentNeeded, "Completed"), Edge(templateKey, signature, rejectedTarget, "Declined"),
                    Edge(templateKey, signature, attention, "default"),
                    Edge(templateKey, paymentNeeded, paymentApproval, "Payment", paymentCondition),
                    Edge(templateKey, paymentNeeded, financialReconciliation ? closeStatus : approvedTarget, "No payment", "default"),
                    Edge(templateKey, paymentApproval, submitPayment, "Approved"),
                    Edge(templateKey, paymentApproval, rejectedTarget, "Rejected"),
                    Edge(templateKey, submitPayment, paymentStatus, "Succeeded"), Edge(templateKey, submitPayment, attention, "default"),
                    .. paymentStatusEdges,
                    Edge(templateKey, closeStatus, synchronize),
                    Edge(templateKey, synchronize, approvedTarget, "Succeeded"), Edge(templateKey, synchronize, attention, "default"),
                    .. notificationEdges,
                    Edge(templateKey, attention, attentionEnd)
                ]));
        return simplifiedBlocks
            ? WithSimplifiedEvidenceBlock(template, primaryEvidenceLabel, secondaryEvidenceLabel)
            : template;
    }

    private static MarketplaceWorkflowTemplate WithSimplifiedEvidenceBlock(
        MarketplaceWorkflowTemplate template,
        string primaryEvidenceLabel,
        string secondaryEvidenceLabel)
    {
        var evidenceKeys = new HashSet<string>(StringComparer.Ordinal)
        {
            "primary-requirement", "secondary-requirement", "request-primary", "process-primary",
            "validate-primary", "correct-primary", "revalidate-primary", "review-primary",
            "request-secondary", "process-secondary", "validate-secondary", "correct-secondary",
            "revalidate-secondary", "review-secondary", "all-evidence-accepted"
        };
        var nodes = template.Graph.Nodes.Select(node => WithStableAssignmentSlot(node)).ToArray();
        var evidenceNodes = nodes.Where(node => evidenceKeys.Contains(node.NodeKey)).ToArray();
        var evidenceNodeIds = evidenceNodes.Select(node => node.NodeId).ToHashSet();
        var exitNodeIds = template.Graph.Edges
            .Where(edge => evidenceNodeIds.Contains(edge.SourceNodeId) && !evidenceNodeIds.Contains(edge.TargetNodeId))
            .Select(edge => edge.SourceNodeId).Distinct().ToArray();
        var block = new WorkflowBlockInstance(
            StableGuid($"insurance-claims:{template.TemplateKey}:block:collect-claim-documents"),
            "collect-documents",
            1,
            "Collect and validate claim documents",
            evidenceNodes.Select(node => node.NodeId).ToArray(),
            evidenceNodes.Single(node => node.NodeKey == "primary-requirement").NodeId,
            exitNodeIds,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["summary"] = $"Collect {primaryEvidenceLabel.ToLowerInvariant()} and {secondaryEvidenceLabel.ToLowerInvariant()}, validate them, request bounded corrections, and route exceptions for human review.",
                ["requirementsJson"] = JsonSerializer.Serialize(new[] { primaryEvidenceLabel, secondaryEvidenceLabel }),
                ["reviewAssignmentSlotKey"] = "adjuster",
                ["exceptionAssignmentSlotKey"] = "claim-supervisor",
                ["maximumCorrectionRounds"] = "2",
                ["overallDeadline"] = "P7D",
                ["reminderInterval"] = "P2D",
                ["maximumReminders"] = "2",
                ["successRoute"] = "Continue to claim assessment",
                ["limitReachedRoute"] = "Resolve automation exception",
                ["failureRoute"] = "Resolve automation exception"
            });
        return template with
        {
            Graph = template.Graph with
            {
                Nodes = nodes,
                Authoring = new WorkflowAuthoringMetadata(
                    WorkflowAuthoringContractVersions.Current, [], [block], new Dictionary<string, string>())
            }
        };
    }

    private static WorkflowNodeDefinition WithStableAssignmentSlot(WorkflowNodeDefinition node)
    {
        if (node.Configuration.GetValueOrDefault("roleSlotKey") is not { Length: > 0 } slot)
            return node;
        var configuration = new Dictionary<string, string>(node.Configuration, StringComparer.Ordinal)
        {
            ["assignmentSlotKey"] = slot,
            ["assignmentMode"] = "Initiator"
        };
        configuration.Remove("roleSlotKey");
        configuration.Remove("assigneeRole");
        return node with { Configuration = configuration };
    }

    private static WorkflowNodeDefinition InsuranceAction(
        string templateKey, string nodeKey, string name, decimal x, decimal y, string actionKey,
        params (string Key, string Value)[] mappings) =>
        Node(templateKey, nodeKey, name, WorkflowNodeType.IntegrationAction, x, y,
            [("connectionId", "00000000-0000-0000-0000-000000000003"),
             ("connectionSlotKey", "claims-system"), ("actionKey", actionKey),
             ("maximumAttempts", "5"), .. mappings]);

    private static WorkflowNodeDefinition EvidenceRequirement(
        string templateKey, string nodeKey, string label, string code, string profile, decimal x, decimal y) =>
        Node(templateKey, nodeKey, label, WorkflowNodeType.EvidenceRequirement, x, y,
            ("requirementCode", code), ("requirementLabel", label), ("participantRoleCode", "claimant"),
            ("minimumFileCount", "1"), ("maximumFileCount", "10"),
            ("acceptedMediaTypes", "image/jpeg,image/png,application/pdf"),
            ("maximumFileSizeBytes", "52428800"), ("dueDuration", "P5D"),
            ("destinationJson", "{\"collection\":\"Evidence\"}"),
            ("verificationPolicyJson", $"{{\"malwareScan\":true,\"analysisProfile\":\"{profile}\"}}"),
            ("reminderPolicyJson", "{\"interval\":\"P2D\",\"maximum\":2}"),
            ("correctionPolicyJson", "{\"maximumRounds\":2}"));

    private static WorkflowNodeDefinition EvidenceRequest(
        string templateKey, string nodeKey, string name, string requirementCode, decimal x, decimal y) =>
        Node(templateKey, nodeKey, name, WorkflowNodeType.ExternalRequest, x, y,
            ("participantRoleCode", "claimant"), ("requestTemplateKey", $"{nodeKey}-message"),
            ("requestKind", "Evidence"), ("requirementCode", requirementCode),
            ("capabilityLifetime", "P7D"), ("dueDuration", "P5D"),
            ("reminderInterval", "P2D"), ("maximumReminders", "2"),
            ("maximumCorrectionRounds", "2"));

    private static WorkflowNodeDefinition EvidenceCorrection(
        string templateKey, string nodeKey, string name, string requirementCode, decimal x, decimal y) =>
        Node(templateKey, nodeKey, name, WorkflowNodeType.RequestCorrection, x, y,
            ("requirementCode", requirementCode), ("participantRoleCode", "claimant"),
            ("correctionTemplateKey", $"{nodeKey}-message"), ("capabilityLifetime", "P5D"),
            ("dueDuration", "P3D"), ("reminderInterval", "P1D"),
            ("maximumReminders", "2"), ("maximumCorrectionRounds", "2"));

    private static WorkflowNodeDefinition Approval(
        string templateKey, string nodeKey, string name, string roleSlotKey, decimal x, decimal y,
        string dueDuration, params (string Key, string Value)[] additional) =>
        Node(templateKey, nodeKey, name, WorkflowNodeType.Approval, x, y,
            [("assignmentMode", "Role"), ("assigneeRole", $"marketplace-{roleSlotKey}"),
             ("roleSlotKey", roleSlotKey), ("completionRule", "AnyOne"),
             ("rejectionRule", "AnyRejects"), ("dueDuration", dueDuration),
             ("reminderBefore", "PT4H"), .. additional]);

    private static string Rules(string logic, params (string Field, string Operator, string Value)[] rules) =>
        JsonSerializer.Serialize(new
        {
            logic,
            rules = rules.Select(value => new
            {
                field = value.Field,
                @operator = value.Operator,
                value = value.Value
            })
        });

    private static string Rules(
        string logic,
        IReadOnlyList<(string Field, string Operator, string Value)> literalRules,
        IReadOnlyList<(string Field, string Operator, string ValueField)> fieldRules)
    {
        var rules = new List<IReadOnlyDictionary<string, string>>();
        rules.AddRange(literalRules.Select(value =>
            (IReadOnlyDictionary<string, string>)new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["field"] = value.Field,
                ["operator"] = value.Operator,
                ["value"] = value.Value
            }));
        rules.AddRange(fieldRules.Select(value =>
            (IReadOnlyDictionary<string, string>)new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["field"] = value.Field,
                ["operator"] = value.Operator,
                ["valueField"] = value.ValueField
            }));
        return JsonSerializer.Serialize(new { logic, rules });
    }

    private static MarketplaceWorkflowTemplate ClaimWorkflow(
        string templateKey,
        string name,
        string workflowCode,
        string description,
        string requirementCode,
        string requirementLabel,
        string analysisProfile,
        string reviewDue,
        bool governedPreflight)
    {
        var start = Node(templateKey, "start", "Start", WorkflowNodeType.Start, 40, 220,
            ("triggerMode", "Automatic"), ("triggerEvent", "DocumentCreated"));
        var claimant = Node(templateKey, "resolve-claimant", "Resolve claimant", WorkflowNodeType.ResolveParticipant, 250, 220,
            ("participantRoleCode", "claimant"), ("resolutionSource", "Api"));
        var policy = Node(templateKey, "find-policy", "Find insurance policy", WorkflowNodeType.IntegrationAction, 480, 220,
            ("connectionId", "00000000-0000-0000-0000-000000000003"),
            ("connectionSlotKey", "claims-system"), ("actionKey", "insurance.policy.find"),
            ("maximumAttempts", "5"));
        var coverage = Node(templateKey, "validate-coverage", "Validate policy coverage", WorkflowNodeType.IntegrationAction, 710, 220,
            ("connectionId", "00000000-0000-0000-0000-000000000003"),
            ("connectionSlotKey", "claims-system"), ("actionKey", "insurance.policy.coverage.validate"),
            ("maximumAttempts", "5"));
        var duplicates = Node(templateKey, "find-duplicates", "Check duplicate claims", WorkflowNodeType.IntegrationAction, 940, 220,
            ("connectionId", "00000000-0000-0000-0000-000000000003"),
            ("connectionSlotKey", "claims-system"), ("actionKey", "insurance.claim.duplicates.find"),
            ("maximumAttempts", "5"));
        var offset = governedPreflight ? 690 : 0;
        var requirement = Node(templateKey, "evidence", requirementLabel, WorkflowNodeType.EvidenceRequirement, 480 + offset, 220,
            ("requirementCode", requirementCode), ("requirementLabel", requirementLabel),
            ("participantRoleCode", "claimant"), ("minimumFileCount", "1"), ("maximumFileCount", "10"),
            ("acceptedMediaTypes", "image/jpeg,image/png,application/pdf"),
            ("maximumFileSizeBytes", "52428800"), ("dueDuration", "P5D"),
            ("destinationJson", "{\"collection\":\"Evidence\"}"),
            ("verificationPolicyJson", $"{{\"malwareScan\":true,\"analysisProfile\":\"{analysisProfile}\"}}"),
            ("reminderPolicyJson", "{\"interval\":\"P2D\",\"maximum\":2}"),
            ("correctionPolicyJson", "{\"maximumRounds\":2}"));
        var request = Node(templateKey, "request-evidence", $"Request {requirementLabel.ToLowerInvariant()}", WorkflowNodeType.ExternalRequest, 730 + offset, 220,
            ("participantRoleCode", "claimant"), ("requestTemplateKey", $"{templateKey}-evidence-request"),
            ("requestKind", "Evidence"), ("requirementCode", requirementCode),
            ("capabilityLifetime", "P7D"), ("dueDuration", "P5D"),
            ("reminderInterval", "P2D"), ("maximumReminders", "2"), ("maximumCorrectionRounds", "2"));
        var gate = Node(templateKey, "evidence-accepted", "Evidence accepted", WorkflowNodeType.WaitForEvidence, 980 + offset, 220,
            ("gateRuleJson", $"{{\"requirementCodes\":[\"{requirementCode}\"],\"allRequiredAccepted\":true}}"));
        var reviewConfiguration = new List<(string Key, string Value)>
        {
            ("assignmentMode", "RoomMembers"),
            ("completionRule", "AnyOne"), ("rejectionRule", "AnyRejects"),
            ("dueDuration", reviewDue), ("reminderBefore", "PT4H")
        };
        if (governedPreflight) reviewConfiguration.Add(("roleSlotKey", "adjuster"));
        var review = Node(templateKey, "adjuster-review", "Adjuster review", WorkflowNodeType.Approval,
            1230 + offset, 220, reviewConfiguration.ToArray());
        var create = Node(templateKey, "create-claim", "Create insurer claim", WorkflowNodeType.IntegrationAction, 1480 + offset, 160,
            ("connectionId", "00000000-0000-0000-0000-000000000003"),
            ("connectionSlotKey", "claims-system"), ("actionKey", "insurance.claim.create"),
            ("maximumAttempts", "5"));
        var approved = Node(templateKey, "created", "Claim created", WorkflowNodeType.End, 1730 + offset, 160,
            ("finalOutcome", "Approved"));
        var rejected = Node(templateKey, "rejected", "Claim rejected", WorkflowNodeType.End, 1480 + offset, 360,
            ("finalOutcome", "Rejected"));
        var needsResolution = Node(templateKey, "needs-resolution", "Automation needs resolution", WorkflowNodeType.End,
            1730 + offset, 360, ("finalOutcome", "Rejected"));

        WorkflowNodeDefinition[] nodes = governedPreflight
            ? new[] { start, claimant, policy, coverage, duplicates, requirement, request, gate, review, create, approved, rejected, needsResolution }
            : [start, claimant, requirement, request, gate, review, create, approved, rejected, needsResolution];
        WorkflowEdgeDefinition[] intakeEdges = governedPreflight
            ? new[] { Edge(templateKey, start, claimant), Edge(templateKey, claimant, policy),
                Edge(templateKey, policy, coverage, "Succeeded"), Edge(templateKey, policy, needsResolution, "default"),
                Edge(templateKey, coverage, duplicates, "Succeeded"), Edge(templateKey, coverage, needsResolution, "default"),
                Edge(templateKey, duplicates, requirement, "Succeeded"), Edge(templateKey, duplicates, needsResolution, "default") }
            : [Edge(templateKey, start, claimant), Edge(templateKey, claimant, requirement)];
        return new(templateKey, name, description, workflowCode, "claim-document",
            new(nodes,
                [.. intakeEdges, Edge(templateKey, requirement, request),
                 Edge(templateKey, request, gate, "Completed"), Edge(templateKey, request, needsResolution, "default"),
                 Edge(templateKey, gate, review), Edge(templateKey, review, create, "Approved"),
                 Edge(templateKey, review, rejected, "Rejected"), Edge(templateKey, create, approved, "Succeeded"),
                 Edge(templateKey, create, needsResolution, "default")]));
    }

    private static WorkflowNodeDefinition Node(
        string templateKey,
        string nodeKey,
        string name,
        WorkflowNodeType nodeType,
        decimal x,
        decimal y,
        params (string Key, string Value)[] configuration) =>
        new(StableGuid($"insurance-claims:{templateKey}:node:{nodeKey}"), nodeKey, name, nodeType, x, y,
            configuration.ToDictionary(value => value.Key, value => value.Value, StringComparer.Ordinal));

    private static WorkflowNodeDefinition CommonNode(
        string packCode,
        string templateKey,
        string nodeKey,
        string name,
        WorkflowNodeType nodeType,
        decimal x,
        decimal y,
        params (string Key, string Value)[] configuration) =>
        new(StableGuid($"{packCode}:{templateKey}:node:{nodeKey}"), nodeKey, name, nodeType, x, y,
            configuration.ToDictionary(value => value.Key, value => value.Value, StringComparer.Ordinal));

    private static WorkflowEdgeDefinition Edge(
        string templateKey,
        WorkflowNodeDefinition source,
        WorkflowNodeDefinition target,
        string? label = null,
        string? condition = null) =>
        new(StableGuid($"insurance-claims:{templateKey}:edge:{source.NodeKey}:{target.NodeKey}:{label}"),
            source.NodeId, target.NodeId, label, condition ?? label);

    private static WorkflowEdgeDefinition CommonEdge(
        string packCode,
        string templateKey,
        WorkflowNodeDefinition source,
        WorkflowNodeDefinition target,
        string? label = null) =>
        new(StableGuid($"{packCode}:{templateKey}:edge:{source.NodeKey}:{target.NodeKey}:{label}"),
            source.NodeId, target.NodeId, label, label);

    private static Guid StableGuid(string value)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return new Guid(bytes.AsSpan(0, 16));
    }

    private static string ManifestSha256(MarketplacePackDefinition definition)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            Converters = { new JsonStringEnumConverter() }
        };
        var legacyConnectionSlots = definition.ConnectionSlots.Select(value => new
        {
            value.SlotKey,
            value.Name,
            value.Description,
            value.Required,
            value.RequiredOperations
        }).ToArray();
        // Published versions retain the exact canonical shape that existed when
        // their manifest identity was issued. New configuration contracts are
        // represented only by forward versions.
        string canonical;
        if (definition.ResourceSlots.Count == 0)
            canonical = JsonSerializer.Serialize(new
            {
                definition.PackCode,
                definition.Version,
                definition.Name,
                definition.Description,
                definition.Publisher,
                definition.Category,
                definition.MinimumPlatformVersion,
                ManifestSha256 = string.Empty,
                definition.DocumentTypes,
                definition.WorkflowTemplates,
                ConnectionSlots = legacyConnectionSlots,
                definition.RoleSlots
            }, options);
        else if (ParseVersion(definition.Version) < new Version(1, 2, 2))
            canonical = JsonSerializer.Serialize(new
            {
                definition.PackCode,
                definition.Version,
                definition.Name,
                definition.Description,
                definition.Publisher,
                definition.Category,
                definition.MinimumPlatformVersion,
                ManifestSha256 = string.Empty,
                definition.DocumentTypes,
                definition.WorkflowTemplates,
                ConnectionSlots = legacyConnectionSlots,
                definition.RoleSlots,
                definition.ResourceSlots
            }, options);
        else if (ParseVersion(definition.Version) < new Version(1, 2, 3))
            canonical = JsonSerializer.Serialize(new
            {
                definition.PackCode,
                definition.Version,
                definition.Name,
                definition.Description,
                definition.Publisher,
                definition.Category,
                definition.MinimumPlatformVersion,
                ManifestSha256 = string.Empty,
                definition.DocumentTypes,
                definition.WorkflowTemplates,
                ConnectionSlots = definition.ConnectionSlots.Select(value => new
                {
                    value.SlotKey,
                    value.Name,
                    value.Description,
                    value.Required,
                    value.RequiredOperations,
                    RequiredOutputMappings = value.RequiredOutputMappings.Select(requirement => new
                    {
                        requirement.OperationKey,
                        requirement.TargetFieldKey,
                        requirement.Description
                    }).ToArray()
                }).ToArray(),
                definition.RoleSlots,
                definition.ResourceSlots
            }, options);
        else if (ParseVersion(definition.Version) < new Version(1, 2, 5))
            canonical = JsonSerializer.Serialize(new
            {
                definition.PackCode,
                definition.Version,
                definition.Name,
                definition.Description,
                definition.Publisher,
                definition.Category,
                definition.MinimumPlatformVersion,
                ManifestSha256 = string.Empty,
                definition.DocumentTypes,
                definition.WorkflowTemplates,
                definition.ConnectionSlots,
                definition.RoleSlots,
                definition.ResourceSlots
            }, options);
        else if (definition.AssignmentSlots.Count == 0)
            canonical = JsonSerializer.Serialize(new
            {
                definition.PackCode,
                definition.Version,
                definition.Name,
                definition.Description,
                definition.Publisher,
                definition.Category,
                definition.MinimumPlatformVersion,
                ManifestSha256 = string.Empty,
                definition.DocumentTypes,
                definition.WorkflowTemplates,
                definition.ConnectionSlots,
                definition.RoleSlots,
                definition.ResourceSlots,
                definition.NotificationTemplates
            }, options);
        else canonical = JsonSerializer.Serialize(
            definition with { ManifestSha256 = string.Empty }, options);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
    }

    private static Version ParseVersion(string value) =>
        Version.TryParse(value, out var parsed) ? parsed : new Version(0, 0);
}
