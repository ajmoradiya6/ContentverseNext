CREATE TABLE repository_access_requests (
    request_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id) ON DELETE CASCADE,
    requester_user_id uuid NOT NULL,
    room_id uuid NOT NULL,
    folder_id uuid NULL,
    repository_role_id uuid NOT NULL REFERENCES repository_roles(repository_role_id),
    justification text NOT NULL CHECK (length(btrim(justification)) BETWEEN 5 AND 1000),
    status text NOT NULL CHECK (status IN ('Pending', 'Approved', 'Rejected', 'Cancelled')),
    desired_expires_at timestamptz NULL,
    requested_at timestamptz NOT NULL DEFAULT now(),
    decided_by text NULL,
    decided_at timestamptz NULL,
    decision_note text NULL,
    FOREIGN KEY (tenant_id, requester_user_id) REFERENCES users(tenant_id, user_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, room_id) REFERENCES rooms(tenant_id, room_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, room_id, folder_id)
        REFERENCES repository_folders(tenant_id, room_id, folder_id) ON DELETE CASCADE,
    CHECK ((status = 'Pending' AND decided_at IS NULL) OR (status <> 'Pending' AND decided_at IS NOT NULL))
);

CREATE UNIQUE INDEX ux_repository_access_requests_pending
    ON repository_access_requests(tenant_id, requester_user_id, room_id, COALESCE(folder_id, '00000000-0000-0000-0000-000000000000'::uuid))
    WHERE status = 'Pending';
CREATE INDEX ix_repository_access_requests_queue
    ON repository_access_requests(tenant_id, status, requested_at DESC);

CREATE TABLE repository_temporary_access_grants (
    grant_id uuid PRIMARY KEY,
    request_id uuid NOT NULL UNIQUE REFERENCES repository_access_requests(request_id) ON DELETE CASCADE,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id) ON DELETE CASCADE,
    user_id uuid NOT NULL,
    room_id uuid NOT NULL,
    folder_id uuid NULL,
    repository_role_id uuid NOT NULL REFERENCES repository_roles(repository_role_id),
    status text NOT NULL CHECK (status IN ('Active', 'Revoked')),
    granted_by text NOT NULL,
    granted_at timestamptz NOT NULL DEFAULT now(),
    expires_at timestamptz NOT NULL,
    review_due_at timestamptz NOT NULL,
    reviewed_by text NULL,
    reviewed_at timestamptz NULL,
    review_note text NULL,
    revoked_at timestamptz NULL,
    FOREIGN KEY (tenant_id, user_id) REFERENCES users(tenant_id, user_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, room_id) REFERENCES rooms(tenant_id, room_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, room_id, folder_id)
        REFERENCES repository_folders(tenant_id, room_id, folder_id) ON DELETE CASCADE,
    CHECK (expires_at > granted_at),
    CHECK (review_due_at <= expires_at),
    CHECK (revoked_at IS NULL OR status = 'Revoked')
);

CREATE INDEX ix_repository_temporary_grants_evaluation
    ON repository_temporary_access_grants(tenant_id, user_id, room_id, expires_at)
    WHERE status = 'Active';
CREATE INDEX ix_repository_temporary_grants_review
    ON repository_temporary_access_grants(tenant_id, review_due_at, expires_at)
    WHERE status = 'Active';

DROP INDEX IF EXISTS ix_audit_events_repository_permission_history;
CREATE INDEX ix_audit_events_repository_permission_history
    ON audit_events (tenant_id, occurred_at DESC, audit_event_id DESC)
    WHERE action IN (
        'repository_role.saved', 'repository_group.saved', 'repository_access.changed',
        'repository_access.inherited', 'repository_permission.report_exported',
        'repository_access.requested', 'repository_access_request.decided',
        'repository_access_grant.reviewed');

CREATE OR REPLACE FUNCTION repository_has_permission(
    requested_tenant_id text,
    requested_room_id uuid,
    requested_folder_id uuid,
    canonical_user_id uuid,
    external_group_ids text[],
    requested_permission_code text)
RETURNS boolean
LANGUAGE plpgsql
STABLE
AS $$
DECLARE
    resolved_scope_id uuid;
BEGIN
    WITH RECURSIVE lineage AS (
        SELECT folder.folder_id, folder.parent_folder_id, 0 AS depth
        FROM repository_folders folder
        WHERE folder.tenant_id = requested_tenant_id AND folder.room_id = requested_room_id
          AND folder.folder_id = requested_folder_id
        UNION ALL
        SELECT parent.folder_id, parent.parent_folder_id, lineage.depth + 1
        FROM repository_folders parent JOIN lineage ON lineage.parent_folder_id = parent.folder_id
        WHERE parent.tenant_id = requested_tenant_id AND parent.room_id = requested_room_id
    ), candidates AS (
        SELECT scope.security_scope_id, lineage.depth
        FROM lineage JOIN repository_security_scopes scope
          ON scope.tenant_id = requested_tenant_id AND scope.room_id = requested_room_id
         AND scope.folder_id = lineage.folder_id
        UNION ALL
        SELECT scope.security_scope_id, 2147483647
        FROM repository_security_scopes scope
        WHERE scope.tenant_id = requested_tenant_id AND scope.room_id = requested_room_id
          AND scope.folder_id IS NULL
    )
    SELECT candidate.security_scope_id INTO resolved_scope_id
    FROM candidates candidate ORDER BY candidate.depth LIMIT 1;

    IF resolved_scope_id IS NULL THEN RETURN true; END IF;

    IF EXISTS (
        SELECT 1 FROM repository_access_assignments assignment
        LEFT JOIN repository_groups group_record
          ON group_record.tenant_id = assignment.tenant_id AND group_record.group_id = assignment.group_id
         AND group_record.is_active
        WHERE assignment.tenant_id = requested_tenant_id AND assignment.security_scope_id = resolved_scope_id
          AND assignment.effect = 'NoAccess' AND (
              (assignment.subject_type = 'User' AND assignment.user_id = canonical_user_id) OR
              (assignment.subject_type = 'Group' AND group_record.group_id IS NOT NULL AND (
                  (group_record.source = 'Native' AND EXISTS (
                      SELECT 1 FROM repository_group_memberships membership
                      WHERE membership.tenant_id = requested_tenant_id AND membership.group_id = group_record.group_id
                        AND membership.user_id = canonical_user_id)) OR
                  (group_record.source = 'External' AND group_record.external_group_id = ANY(COALESCE(external_group_ids, ARRAY[]::text[])))
              )))
    ) THEN RETURN false; END IF;

    IF EXISTS (
        SELECT 1 FROM repository_access_assignments assignment
        JOIN repository_roles role_record ON role_record.repository_role_id = assignment.repository_role_id AND role_record.is_active
        JOIN repository_role_permissions role_permission ON role_permission.repository_role_id = role_record.repository_role_id
             AND role_permission.permission_code = requested_permission_code
        LEFT JOIN repository_groups group_record
          ON group_record.tenant_id = assignment.tenant_id AND group_record.group_id = assignment.group_id AND group_record.is_active
        WHERE assignment.tenant_id = requested_tenant_id AND assignment.security_scope_id = resolved_scope_id
          AND assignment.effect = 'Allow' AND (
              (assignment.subject_type = 'User' AND assignment.user_id = canonical_user_id) OR
              (assignment.subject_type = 'Group' AND group_record.group_id IS NOT NULL AND (
                  (group_record.source = 'Native' AND EXISTS (
                      SELECT 1 FROM repository_group_memberships membership
                      WHERE membership.tenant_id = requested_tenant_id AND membership.group_id = group_record.group_id
                        AND membership.user_id = canonical_user_id)) OR
                  (group_record.source = 'External' AND group_record.external_group_id = ANY(COALESCE(external_group_ids, ARRAY[]::text[])))
              )))
    ) THEN RETURN true; END IF;

    RETURN EXISTS (
        SELECT 1
        FROM repository_temporary_access_grants grant_record
        JOIN repository_roles role_record ON role_record.repository_role_id = grant_record.repository_role_id AND role_record.is_active
        JOIN repository_role_permissions role_permission ON role_permission.repository_role_id = role_record.repository_role_id
             AND role_permission.permission_code = requested_permission_code
        WHERE grant_record.tenant_id = requested_tenant_id AND grant_record.user_id = canonical_user_id
          AND grant_record.room_id = requested_room_id AND grant_record.status = 'Active'
          AND grant_record.expires_at > now()
          AND (grant_record.folder_id IS NULL OR grant_record.folder_id = requested_folder_id OR EXISTS (
              WITH RECURSIVE ancestors AS (
                  SELECT folder.folder_id, folder.parent_folder_id
                  FROM repository_folders folder
                  WHERE folder.tenant_id = requested_tenant_id AND folder.room_id = requested_room_id
                    AND folder.folder_id = requested_folder_id
                  UNION ALL
                  SELECT parent.folder_id, parent.parent_folder_id
                  FROM repository_folders parent JOIN ancestors ON ancestors.parent_folder_id = parent.folder_id
                  WHERE parent.tenant_id = requested_tenant_id AND parent.room_id = requested_room_id
              ) SELECT 1 FROM ancestors WHERE ancestors.folder_id = grant_record.folder_id
          )));
END;
$$;

COMMENT ON TABLE repository_access_requests IS
    'User access requests requiring an administrator decision.';
COMMENT ON TABLE repository_temporary_access_grants IS
    'Approved time-bound direct-user access evaluated alongside inherited repository ACLs.';
