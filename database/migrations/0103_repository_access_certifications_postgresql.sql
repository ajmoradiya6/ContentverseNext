CREATE TABLE repository_access_certification_campaigns (
    campaign_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id) ON DELETE CASCADE,
    name text NOT NULL CHECK (length(btrim(name)) BETWEEN 3 AND 160),
    room_id uuid NOT NULL,
    folder_id uuid NULL,
    resource_name text NOT NULL,
    starts_at timestamptz NOT NULL,
    due_at timestamptz NOT NULL,
    status text NOT NULL CHECK (status IN ('Scheduled', 'Active', 'Completed', 'Cancelled')),
    row_version bigint NOT NULL DEFAULT 1 CHECK (row_version > 0),
    created_by text NOT NULL,
    completed_at timestamptz NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, room_id) REFERENCES rooms(tenant_id, room_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, room_id, folder_id)
        REFERENCES repository_folders(tenant_id, room_id, folder_id) ON DELETE CASCADE,
    CHECK (due_at > starts_at),
    CHECK ((status = 'Completed' AND completed_at IS NOT NULL) OR status <> 'Completed')
);

CREATE TABLE repository_access_certification_items (
    certification_item_id uuid PRIMARY KEY,
    campaign_id uuid NOT NULL REFERENCES repository_access_certification_campaigns(campaign_id) ON DELETE CASCADE,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id) ON DELETE CASCADE,
    item_type text NOT NULL CHECK (item_type IN ('PermanentAssignment', 'TemporaryGrant')),
    source_id uuid NOT NULL,
    subject_type text NOT NULL CHECK (subject_type IN ('User', 'Group')),
    subject_id uuid NOT NULL,
    subject_name text NOT NULL,
    role_name text NOT NULL,
    source_resource_name text NOT NULL,
    access_expires_at timestamptz NULL,
    decision text NOT NULL DEFAULT 'Pending' CHECK (decision IN ('Pending', 'Attested', 'Extended', 'Revoked')),
    decided_by_user_id uuid NULL,
    decided_by text NULL,
    decided_at timestamptz NULL,
    decision_note text NULL,
    snapshot_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    created_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, decided_by_user_id) REFERENCES users(tenant_id, user_id) ON DELETE RESTRICT,
    UNIQUE (campaign_id, item_type, source_id),
    CHECK ((decision = 'Pending' AND decided_at IS NULL) OR (decision <> 'Pending' AND decided_at IS NOT NULL))
);

CREATE INDEX ix_repository_certification_campaign_queue
    ON repository_access_certification_campaigns(tenant_id, status, starts_at, due_at);
CREATE INDEX ix_repository_certification_item_queue
    ON repository_access_certification_items(tenant_id, campaign_id, decision);

COMMENT ON TABLE repository_access_certification_campaigns IS
    'Scheduled room/folder access review campaigns with immutable completion evidence.';
COMMENT ON TABLE repository_access_certification_items IS
    'Snapshot of permanent assignments and temporary grants reviewed by delegated owners.';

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
        'repository_access_certification.report_exported'
    );
