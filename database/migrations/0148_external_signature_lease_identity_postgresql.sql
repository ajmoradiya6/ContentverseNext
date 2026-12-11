ALTER TABLE external_signature_envelopes
    ADD COLUMN lease_id uuid NULL;

-- Existing leases predate per-claim identity and cannot be completed safely.
UPDATE external_signature_envelopes
SET lease_owner = NULL, lease_expires_at = NULL, lease_id = NULL
WHERE lease_owner IS NOT NULL OR lease_expires_at IS NOT NULL;

ALTER TABLE external_signature_envelopes
    ADD CONSTRAINT ck_external_signature_envelopes_lease_identity CHECK (
        (lease_owner IS NULL AND lease_expires_at IS NULL AND lease_id IS NULL)
        OR
        (lease_owner IS NOT NULL AND lease_expires_at IS NOT NULL AND lease_id IS NOT NULL));

CREATE UNIQUE INDEX ux_external_signature_envelopes_lease_id
    ON external_signature_envelopes(lease_id)
    WHERE lease_id IS NOT NULL;
