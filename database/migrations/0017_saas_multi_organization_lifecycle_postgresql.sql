ALTER TABLE saas_direct_signup_organizations
    DROP CONSTRAINT saas_direct_signup_organizations_pkey;

ALTER TABLE saas_direct_signup_organizations
    ADD PRIMARY KEY (provider_id, provider_subject, tenant_id);

ALTER TABLE tenants
    DROP CONSTRAINT tenants_status_check;

ALTER TABLE tenants
    ADD CONSTRAINT tenants_status_check
        CHECK (status IN ('Active', 'Suspended', 'PendingDeletion', 'Deleted')),
    ADD COLUMN deletion_requested_at timestamptz NULL,
    ADD COLUMN scheduled_deletion_at timestamptz NULL,
    ADD COLUMN deletion_requested_by_user_id uuid NULL,
    ADD CONSTRAINT tenants_deletion_schedule_check
        CHECK (
            (status <> 'PendingDeletion'
                AND deletion_requested_at IS NULL
                AND scheduled_deletion_at IS NULL
                AND deletion_requested_by_user_id IS NULL)
            OR
            (status = 'PendingDeletion'
                AND deletion_requested_at IS NOT NULL
                AND scheduled_deletion_at IS NOT NULL
                AND scheduled_deletion_at > deletion_requested_at
                AND deletion_requested_by_user_id IS NOT NULL)
        );

CREATE INDEX ix_tenants_scheduled_deletion
    ON tenants(scheduled_deletion_at)
    WHERE status = 'PendingDeletion';
