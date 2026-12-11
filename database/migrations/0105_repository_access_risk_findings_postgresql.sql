CREATE TABLE repository_access_risk_findings (
    finding_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id) ON DELETE CASCADE,
    fingerprint text NOT NULL CHECK (length(fingerprint) BETWEEN 16 AND 500),
    category text NOT NULL CHECK (category IN (
        'InactiveAccount', 'DormantAccount', 'PrivilegedAccess', 'SensitiveRole',
        'DirectAssignment', 'ConflictingRules', 'OverdueTemporaryAccess')),
    severity text NOT NULL CHECK (severity IN ('Critical', 'High', 'Medium', 'Low')),
    status text NOT NULL DEFAULT 'Open' CHECK (status IN ('Open', 'Acknowledged', 'Resolved')),
    title text NOT NULL,
    description text NOT NULL,
    recommendation text NOT NULL,
    subject_type text NULL CHECK (subject_type IS NULL OR subject_type IN ('User', 'Group')),
    subject_id uuid NULL,
    subject_name text NULL,
    role_name text NULL,
    room_id uuid NULL,
    folder_id uuid NULL,
    resource_name text NULL,
    source_type text NOT NULL,
    source_id uuid NOT NULL,
    evidence_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    first_detected_at timestamptz NOT NULL DEFAULT now(),
    last_detected_at timestamptz NOT NULL DEFAULT now(),
    acknowledged_by text NULL,
    acknowledged_at timestamptz NULL,
    resolved_at timestamptz NULL,
    row_version bigint NOT NULL DEFAULT 1 CHECK (row_version > 0),
    updated_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, fingerprint),
    FOREIGN KEY (tenant_id, room_id) REFERENCES rooms(tenant_id, room_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, room_id, folder_id)
        REFERENCES repository_folders(tenant_id, room_id, folder_id) ON DELETE CASCADE,
    CHECK ((room_id IS NOT NULL) OR (folder_id IS NULL))
);

CREATE INDEX ix_repository_access_risk_triage
    ON repository_access_risk_findings(tenant_id, status, severity, last_detected_at DESC);
CREATE INDEX ix_repository_access_risk_location
    ON repository_access_risk_findings(tenant_id, room_id, folder_id);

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
        'repository_access_certification_template.saved', 'repository_access_certification.bulk_attested',
        'repository_access_risk.scanned', 'repository_access_risk.triaged'
    );

COMMENT ON TABLE repository_access_risk_findings IS
    'Explainable, deployment-neutral repository access risks with durable administrator triage state.';
