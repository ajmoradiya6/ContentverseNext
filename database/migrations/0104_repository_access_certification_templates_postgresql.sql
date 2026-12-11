CREATE TABLE repository_access_certification_templates (
    template_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id) ON DELETE CASCADE,
    name text NOT NULL CHECK (length(btrim(name)) BETWEEN 3 AND 160),
    room_id uuid NOT NULL,
    folder_id uuid NULL,
    resource_name text NOT NULL,
    interval_months integer NOT NULL CHECK (interval_months IN (1, 3, 6, 12)),
    review_window_days integer NOT NULL CHECK (review_window_days BETWEEN 1 AND 90),
    next_run_at timestamptz NOT NULL,
    last_generated_at timestamptz NULL,
    is_active boolean NOT NULL DEFAULT true,
    row_version bigint NOT NULL DEFAULT 1 CHECK (row_version > 0),
    created_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_by text NOT NULL,
    updated_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, room_id) REFERENCES rooms(tenant_id, room_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, room_id, folder_id)
        REFERENCES repository_folders(tenant_id, room_id, folder_id) ON DELETE CASCADE
);

ALTER TABLE repository_access_certification_campaigns
    ADD COLUMN template_id uuid NULL REFERENCES repository_access_certification_templates(template_id) ON DELETE SET NULL,
    ADD COLUMN generated_for timestamptz NULL;

CREATE UNIQUE INDEX ux_repository_certification_campaign_template_cycle
    ON repository_access_certification_campaigns(template_id, generated_for)
    WHERE template_id IS NOT NULL AND generated_for IS NOT NULL;
CREATE INDEX ix_repository_certification_template_queue
    ON repository_access_certification_templates(is_active, next_run_at)
    WHERE is_active;

DROP INDEX IF EXISTS ix_audit_events_repository_permission_history;
CREATE INDEX ix_audit_events_repository_permission_history
    ON audit_events(tenant_id, occurred_at DESC, audit_event_id DESC)
    WHERE action IN (
        'repository_role.saved', 'repository_group.saved', 'repository_access.changed',
        'repository_access.inherited', 'repository_permission.report_exported',
        'repository_access.requested', 'repository_access_request.decided',
        'repository_access_grant.reviewed', 'repository_governance_policy.saved',
        'repository_approval_delegation.saved', 'repository_approval_delegation.inherited',
        'repository_access_certification.created', 'repository_access_certification.item_decided',
        'repository_access_certification.report_exported',
        'repository_access_certification_template.saved', 'repository_access_certification.bulk_attested'
    );

COMMENT ON TABLE repository_access_certification_templates IS
    'Reusable monthly, quarterly, semiannual, or annual certification schedules shared by SaaS and on-premises deployments.';
