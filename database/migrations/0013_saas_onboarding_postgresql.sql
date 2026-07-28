ALTER TABLE saas_subscriptions
    DROP CONSTRAINT saas_subscriptions_purchased_seats_check,
    DROP CONSTRAINT saas_subscriptions_status_check;

ALTER TABLE saas_subscriptions
    ADD CONSTRAINT saas_subscriptions_purchased_seats_check
        CHECK (purchased_seats >= 0),
    ADD CONSTRAINT saas_subscriptions_status_check
        CHECK (status IN ('Setup', 'Trialing', 'Active', 'PastDue', 'Suspended', 'Cancelled')),
    ADD CONSTRAINT saas_subscriptions_setup_capacity_check
        CHECK (status <> 'Setup' OR purchased_seats = 0);

ALTER TABLE saas_member_invitations
    ADD COLUMN token_hash bytea NULL;

UPDATE saas_member_invitations
SET token_hash = decode(md5(invitation_id::text || random()::text), 'hex')
WHERE token_hash IS NULL;

ALTER TABLE saas_member_invitations
    ALTER COLUMN token_hash SET NOT NULL;

CREATE UNIQUE INDEX uq_saas_member_invitations_token_hash
    ON saas_member_invitations(token_hash);

CREATE TABLE saas_direct_signup_organizations (
    provider_id text NOT NULL,
    provider_subject text NOT NULL,
    tenant_id text NOT NULL UNIQUE REFERENCES tenants(tenant_id),
    created_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (provider_id, provider_subject)
);

CREATE INDEX ix_saas_direct_signup_organizations_tenant
    ON saas_direct_signup_organizations(tenant_id);
