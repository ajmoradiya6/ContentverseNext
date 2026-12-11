CREATE TABLE repository_approval_scopes (
    approval_scope_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id) ON DELETE CASCADE,
    room_id uuid NOT NULL,
    folder_id uuid NULL,
    row_version bigint NOT NULL DEFAULT 1 CHECK (row_version > 0),
    updated_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, room_id) REFERENCES rooms(tenant_id, room_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, room_id, folder_id)
        REFERENCES repository_folders(tenant_id, room_id, folder_id) ON DELETE CASCADE
);

CREATE UNIQUE INDEX uq_repository_approval_scopes_room
    ON repository_approval_scopes(tenant_id, room_id) WHERE folder_id IS NULL;
CREATE UNIQUE INDEX uq_repository_approval_scopes_folder
    ON repository_approval_scopes(tenant_id, room_id, folder_id) WHERE folder_id IS NOT NULL;

CREATE TABLE repository_approval_assignments (
    approval_assignment_id uuid PRIMARY KEY,
    approval_scope_id uuid NOT NULL REFERENCES repository_approval_scopes(approval_scope_id) ON DELETE CASCADE,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id) ON DELETE CASCADE,
    subject_type text NOT NULL CHECK (subject_type IN ('User', 'Group')),
    user_id uuid NULL,
    group_id uuid NULL,
    created_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, user_id) REFERENCES users(tenant_id, user_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, group_id) REFERENCES repository_groups(tenant_id, group_id) ON DELETE CASCADE,
    CHECK (
        (subject_type = 'User' AND user_id IS NOT NULL AND group_id IS NULL)
        OR (subject_type = 'Group' AND group_id IS NOT NULL AND user_id IS NULL)
    )
);

CREATE UNIQUE INDEX ux_repository_approval_assignments_user
    ON repository_approval_assignments(approval_scope_id, user_id) WHERE subject_type = 'User';
CREATE UNIQUE INDEX ux_repository_approval_assignments_group
    ON repository_approval_assignments(approval_scope_id, group_id) WHERE subject_type = 'Group';
CREATE INDEX ix_repository_approval_assignments_subject
    ON repository_approval_assignments(tenant_id, subject_type, user_id, group_id);

DROP INDEX IF EXISTS ix_audit_events_repository_permission_history;
CREATE INDEX ix_audit_events_repository_permission_history
    ON audit_events (tenant_id, occurred_at DESC, audit_event_id DESC)
    WHERE action IN (
        'repository_role.saved', 'repository_group.saved', 'repository_access.changed',
        'repository_access.inherited', 'repository_permission.report_exported',
        'repository_access.requested', 'repository_access_request.decided',
        'repository_access_grant.reviewed', 'repository_governance_policy.saved',
        'repository_approval_delegation.saved', 'repository_approval_delegation.inherited');

COMMENT ON TABLE repository_approval_scopes IS
    'Room and folder approval delegation boundaries. The nearest configured scope overrides inherited approvers.';
COMMENT ON TABLE repository_approval_assignments IS
    'Users or native/directory groups allowed to decide access requests and review grants within an approval scope.';
