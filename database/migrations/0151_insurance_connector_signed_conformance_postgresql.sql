ALTER TABLE insurance_connector_adapters
    ADD COLUMN evidence_signature text NULL,
    ADD COLUMN evidence_signing_key_id text NULL;

ALTER TABLE insurance_connector_adapters
    ADD CONSTRAINT ck_insurance_connector_signed_evidence
    CHECK ((evidence_signature IS NULL) = (evidence_signing_key_id IS NULL));

UPDATE insurance_connector_adapters
SET status = 'Suspended', financial_actions_enabled = false,
    business_approval_reference = NULL, updated_at = now()
WHERE status IN ('Certified', 'Active')
  AND (evidence_signature IS NULL OR evidence_signing_key_id IS NULL);

ALTER TABLE insurance_connector_certification_events
    ADD COLUMN evidence_signature text NULL,
    ADD COLUMN evidence_signing_key_id text NULL;

COMMENT ON COLUMN insurance_connector_adapters.evidence_signature IS
    'Base64 HMAC signature over canonical conformance evidence; verified before certification.';

COMMENT ON COLUMN insurance_connector_adapters.evidence_signing_key_id IS
    'Non-secret identifier of the server-managed key used to sign conformance evidence.';
