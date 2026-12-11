namespace Contentverse.Modules.Configuration;

/// <summary>
/// Self-contained canonical wire contract for customer-owned insurer adapters.
/// Keep this document aligned with the canonical records and conformance evaluator.
/// </summary>
public static class InsuranceConnectorJsonSchemaCatalog
{
    public static readonly string Json = $$"""
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "$id": "urn:contentverse:insurance:{{InsuranceConnectorContract.ContractVersion}}:schema-catalog",
          "title": "Contentverse canonical insurance connector contract {{InsuranceConnectorContract.ContractVersion}}",
          "description": "Insurer-neutral request and response payloads verified by conformance suite {{InsuranceConnectorContract.ConformanceSuiteVersion}}.",
          "x-contentverse-contract-version": "{{InsuranceConnectorContract.ContractVersion}}",
          "x-contentverse-conformance-suite-version": "{{InsuranceConnectorContract.ConformanceSuiteVersion}}",
          "$defs": {
            "InsuranceExternalReference": {
              "type": "object",
              "additionalProperties": false,
              "required": ["system", "type", "value"],
              "properties": {
                "system": { "type": "string", "minLength": 1, "maxLength": 80 },
                "type": { "type": "string", "minLength": 1, "maxLength": 80 },
                "value": { "type": "string", "minLength": 1, "maxLength": 240 }
              }
            },
            "InsuranceMoney": {
              "type": "object",
              "additionalProperties": false,
              "required": ["amount", "currency"],
              "properties": {
                "amount": { "type": "number", "minimum": 0, "maximum": 1000000000 },
                "currency": { "type": "string", "pattern": "^[A-Z]{3}$" }
              }
            },
            "InsuranceDateRange": {
              "type": "object",
              "additionalProperties": false,
              "required": ["startsOn", "endsOn"],
              "properties": {
                "startsOn": { "type": "string", "format": "date" },
                "endsOn": { "type": ["string", "null"], "format": "date" }
              }
            },
            "InsurancePolicyLookupRequest": {
              "type": "object",
              "additionalProperties": false,
              "required": ["policyNumber", "insuredExternalId", "claimantExternalId", "lossDate", "matchAttributes"],
              "properties": {
                "policyNumber": { "type": ["string", "null"], "maxLength": 200 },
                "insuredExternalId": { "type": ["string", "null"], "maxLength": 200 },
                "claimantExternalId": { "type": ["string", "null"], "maxLength": 200 },
                "lossDate": { "type": "string", "format": "date" },
                "matchAttributes": { "type": ["object", "null"], "maxProperties": 50, "additionalProperties": { "type": "string", "maxLength": 500 } }
              }
            },
            "InsurancePolicySummary": {
              "type": "object",
              "additionalProperties": false,
              "required": ["policyId", "policyNumber", "status", "effectivePeriod", "externalReferences"],
              "properties": {
                "policyId": { "type": "string", "minLength": 1, "maxLength": 200 },
                "policyNumber": { "type": "string", "minLength": 1, "maxLength": 200 },
                "status": { "type": "string", "minLength": 1, "maxLength": 80 },
                "effectivePeriod": { "$ref": "#/$defs/InsuranceDateRange" },
                "externalReferences": { "type": "array", "maxItems": 100, "items": { "$ref": "#/$defs/InsuranceExternalReference" } }
              }
            },
            "InsurancePolicyLookupResponse": {
              "type": "object",
              "additionalProperties": false,
              "required": ["policies", "resultSetComplete"],
              "properties": {
                "policies": { "type": "array", "maxItems": 100, "items": { "$ref": "#/$defs/InsurancePolicySummary" } },
                "resultSetComplete": { "type": "boolean" }
              }
            },
            "InsuranceCoverageValidationRequest": {
              "type": "object",
              "additionalProperties": false,
              "required": ["policyId", "lossDate", "lossType", "jurisdiction", "riskAttributes"],
              "properties": {
                "policyId": { "type": "string", "minLength": 1, "maxLength": 200 },
                "lossDate": { "type": "string", "format": "date" },
                "lossType": { "type": "string", "minLength": 1, "maxLength": 120 },
                "jurisdiction": { "type": ["string", "null"], "maxLength": 120 },
                "riskAttributes": { "type": ["object", "null"], "maxProperties": 50, "additionalProperties": { "type": "string", "maxLength": 500 } }
              }
            },
            "InsuranceCoverageDecision": {
              "type": "object",
              "additionalProperties": false,
              "required": ["coverageCode", "covered", "limit", "deductible", "decisionCode", "explanation"],
              "properties": {
                "coverageCode": { "type": "string", "minLength": 1, "maxLength": 120 },
                "covered": { "type": "boolean" },
                "limit": { "oneOf": [{ "$ref": "#/$defs/InsuranceMoney" }, { "type": "null" }] },
                "deductible": { "oneOf": [{ "$ref": "#/$defs/InsuranceMoney" }, { "type": "null" }] },
                "decisionCode": { "type": "string", "minLength": 1, "maxLength": 120 },
                "explanation": { "type": ["string", "null"], "maxLength": 2000 }
              }
            },
            "InsuranceCoverageValidationResponse": {
              "type": "object",
              "additionalProperties": false,
              "required": ["policyInForce", "decisions", "evaluatedAt"],
              "properties": {
                "policyInForce": { "type": "boolean" },
                "decisions": { "type": "array", "maxItems": 100, "items": { "$ref": "#/$defs/InsuranceCoverageDecision" } },
                "evaluatedAt": { "type": "string", "format": "date-time" }
              }
            },
            "InsuranceDuplicateClaimRequest": {
              "type": "object",
              "additionalProperties": false,
              "required": ["policyId", "lossDate", "lossType", "partyReferences", "matchAttributes"],
              "properties": {
                "policyId": { "type": "string", "minLength": 1, "maxLength": 200 },
                "lossDate": { "type": "string", "format": "date" },
                "lossType": { "type": "string", "minLength": 1, "maxLength": 120 },
                "partyReferences": { "type": "array", "maxItems": 100, "items": { "$ref": "#/$defs/InsuranceExternalReference" } },
                "matchAttributes": { "type": ["object", "null"], "maxProperties": 50, "additionalProperties": { "type": "string", "maxLength": 500 } }
              }
            },
            "InsuranceDuplicateClaimCandidate": {
              "type": "object",
              "additionalProperties": false,
              "required": ["claimId", "claimNumber", "matchScore", "status", "matchReasons"],
              "properties": {
                "claimId": { "type": "string", "minLength": 1, "maxLength": 200 },
                "claimNumber": { "type": "string", "minLength": 1, "maxLength": 200 },
                "matchScore": { "type": "number", "minimum": 0, "maximum": 100 },
                "status": { "type": "string", "minLength": 1, "maxLength": 80 },
                "matchReasons": { "type": "array", "maxItems": 20, "items": { "type": "string", "minLength": 1, "maxLength": 240 } }
              }
            },
            "InsuranceDuplicateClaimResponse": {
              "type": "object",
              "additionalProperties": false,
              "required": ["candidates"],
              "properties": {
                "candidates": { "type": "array", "maxItems": 100, "items": { "$ref": "#/$defs/InsuranceDuplicateClaimCandidate" } }
              }
            },
            "InsuranceClaimFinancialsRequest": {
              "type": "object",
              "additionalProperties": false,
              "required": ["claimId"],
              "properties": { "claimId": { "type": "string", "minLength": 1, "maxLength": 200 } }
            },
            "InsuranceClaimFinancialsResponse": {
              "type": "object",
              "additionalProperties": false,
              "required": ["claimId", "incurred", "paid", "outstandingReserve", "asOf"],
              "properties": {
                "claimId": { "type": "string", "minLength": 1, "maxLength": 200 },
                "incurred": { "$ref": "#/$defs/InsuranceMoney" },
                "paid": { "$ref": "#/$defs/InsuranceMoney" },
                "outstandingReserve": { "$ref": "#/$defs/InsuranceMoney" },
                "asOf": { "type": "string", "format": "date-time" }
              }
            },
            "InsuranceClaimCreateRequest": {
              "type": "object",
              "additionalProperties": false,
              "required": ["idempotencyKey", "workflowInstanceId", "documentId", "policyId", "lossDate", "lossType", "jurisdiction", "claimFields", "partyReferences"],
              "properties": {
                "idempotencyKey": { "type": "string", "minLength": 1, "maxLength": 120 },
                "workflowInstanceId": { "type": "string", "format": "uuid" },
                "documentId": { "type": "string", "format": "uuid" },
                "policyId": { "type": "string", "minLength": 1, "maxLength": 200 },
                "lossDate": { "type": "string", "format": "date" },
                "lossType": { "type": "string", "minLength": 1, "maxLength": 120 },
                "jurisdiction": { "type": ["string", "null"], "maxLength": 120 },
                "claimFields": { "type": "object", "maxProperties": 100, "additionalProperties": { "type": "string", "maxLength": 2000 } },
                "partyReferences": { "type": "array", "maxItems": 100, "items": { "$ref": "#/$defs/InsuranceExternalReference" } }
              }
            },
            "InsuranceClaimStatusUpdateRequest": {
              "type": "object",
              "additionalProperties": false,
              "required": ["idempotencyKey", "workflowInstanceId", "claimId", "currentStatus", "targetStatus", "approvalReference", "statusFields"],
              "properties": {
                "idempotencyKey": { "type": "string", "minLength": 1, "maxLength": 120 },
                "workflowInstanceId": { "type": "string", "format": "uuid" },
                "claimId": { "type": "string", "minLength": 1, "maxLength": 200 },
                "currentStatus": { "type": "string", "minLength": 1, "maxLength": 80 },
                "targetStatus": { "type": "string", "minLength": 1, "maxLength": 80 },
                "approvalReference": { "type": "string", "minLength": 1, "maxLength": 200 },
                "statusFields": { "type": ["object", "null"], "maxProperties": 100, "additionalProperties": { "type": "string", "maxLength": 2000 } }
              }
            },
            "InsuranceClaimMutationResponse": {
              "type": "object",
              "additionalProperties": false,
              "required": ["claimId", "claimNumber", "status", "duplicateRequest", "updatedAt"],
              "properties": {
                "claimId": { "type": "string", "minLength": 1, "maxLength": 200 },
                "claimNumber": { "type": "string", "minLength": 1, "maxLength": 200 },
                "status": { "type": "string", "minLength": 1, "maxLength": 80 },
                "duplicateRequest": { "type": "boolean" },
                "updatedAt": { "type": "string", "format": "date-time" }
              }
            },
            "InsuranceApprovedPaymentInstructionRequest": {
              "type": "object",
              "additionalProperties": false,
              "required": ["idempotencyKey", "workflowInstanceId", "claimId", "approvalReference", "amount", "payeeExternalId", "paymentMethodCode", "paymentFields"],
              "properties": {
                "idempotencyKey": { "type": "string", "minLength": 1, "maxLength": 120 },
                "workflowInstanceId": { "type": "string", "format": "uuid" },
                "claimId": { "type": "string", "minLength": 1, "maxLength": 200 },
                "approvalReference": { "type": "string", "minLength": 1, "maxLength": 200 },
                "amount": { "$ref": "#/$defs/InsuranceMoney" },
                "payeeExternalId": { "type": "string", "minLength": 1, "maxLength": 200 },
                "paymentMethodCode": { "type": "string", "minLength": 1, "maxLength": 120 },
                "paymentFields": { "type": ["object", "null"], "maxProperties": 100, "additionalProperties": { "type": "string", "maxLength": 2000 } }
              }
            },
            "InsurancePaymentSubmissionResponse": {
              "type": "object",
              "additionalProperties": false,
              "required": ["paymentId", "status", "duplicateRequest", "submittedAt"],
              "properties": {
                "paymentId": { "type": "string", "minLength": 1, "maxLength": 200 },
                "status": { "type": "string", "minLength": 1, "maxLength": 80 },
                "duplicateRequest": { "type": "boolean" },
                "submittedAt": { "type": "string", "format": "date-time" }
              }
            },
            "InsurancePaymentStatusRequest": {
              "type": "object",
              "additionalProperties": false,
              "required": ["claimId", "paymentId"],
              "properties": {
                "claimId": { "type": "string", "minLength": 1, "maxLength": 200 },
                "paymentId": { "type": "string", "minLength": 1, "maxLength": 200 }
              }
            },
            "InsurancePaymentStatusResponse": {
              "type": "object",
              "additionalProperties": false,
              "required": ["claimId", "paymentId", "status", "amount", "providerReference", "asOf"],
              "properties": {
                "claimId": { "type": "string", "minLength": 1, "maxLength": 200 },
                "paymentId": { "type": "string", "minLength": 1, "maxLength": 200 },
                "status": { "type": "string", "minLength": 1, "maxLength": 80 },
                "amount": { "$ref": "#/$defs/InsuranceMoney" },
                "providerReference": { "type": ["string", "null"], "maxLength": 240 },
                "asOf": { "type": "string", "format": "date-time" }
              }
            }
          }
        }
        """;
}
