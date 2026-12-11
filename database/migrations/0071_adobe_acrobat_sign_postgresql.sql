ALTER TABLE external_signature_envelopes
    DROP CONSTRAINT external_signature_envelopes_provider_code_check;

ALTER TABLE external_signature_envelopes
    ADD CONSTRAINT external_signature_envelopes_provider_code_check
    CHECK (provider_code IN ('docusign', 'adobe-sign'));

COMMENT ON COLUMN external_signature_envelopes.provider_code IS
    'External signature provider responsible for the durable agreement lifecycle.';
