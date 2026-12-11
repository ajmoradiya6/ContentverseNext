ALTER TABLE form_custom_hosts
    ADD COLUMN health_lease_id uuid NULL,
    ADD COLUMN health_lease_until timestamptz NULL;

-- Timestamp-free legacy selection did not establish exclusive ownership. Clear any
-- in-flight assumption during upgrade before enforcing paired lease identity.
UPDATE form_custom_hosts
SET health_lease_id = NULL,
    health_lease_until = NULL;

ALTER TABLE form_custom_hosts
    ADD CONSTRAINT ck_form_custom_hosts_health_lease_pair
    CHECK ((health_lease_id IS NULL) = (health_lease_until IS NULL));

CREATE INDEX ix_form_custom_hosts_health_claim
    ON form_custom_hosts(status,health_lease_until,last_health_checked_at)
    WHERE status IN ('CertificatePending','Active','Degraded');
