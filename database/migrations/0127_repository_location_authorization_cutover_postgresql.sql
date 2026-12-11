DO $$
DECLARE
    pending_reviews bigint;
    unarchived_grants bigint;
    unconfigured_rooms bigint;
    empty_scopes bigint;
    scopes_without_browse bigint;
    scopes_without_manager bigint;
BEGIN
    SELECT count(*) INTO pending_reviews
    FROM legacy_document_access_grants_archive
    WHERE disposition = 'PendingReview';
    IF pending_reviews > 0 THEN
        RAISE EXCEPTION
            'Repository authorization cutover blocked: % legacy document grants still require review.',
            pending_reviews USING ERRCODE = '23514';
    END IF;

    SELECT count(*) INTO unarchived_grants
    FROM document_access_grants legacy
    WHERE NOT EXISTS (
        SELECT 1 FROM legacy_document_access_grants_archive archive
        WHERE archive.grant_id = legacy.grant_id);
    IF unarchived_grants > 0 THEN
        RAISE EXCEPTION
            'Repository authorization cutover blocked: % legacy document grants are not archived.',
            unarchived_grants USING ERRCODE = '23514';
    END IF;

    SELECT count(*) INTO unconfigured_rooms
    FROM rooms room
    WHERE room.status = 'Active'
      AND NOT EXISTS (
          SELECT 1 FROM repository_security_scopes scope
          WHERE scope.tenant_id = room.tenant_id
            AND scope.room_id = room.room_id
            AND scope.folder_id IS NULL);
    IF unconfigured_rooms > 0 THEN
        RAISE EXCEPTION
            'Repository authorization cutover blocked: % active rooms do not have room access configured.',
            unconfigured_rooms USING ERRCODE = '23514';
    END IF;

    SELECT count(*) INTO empty_scopes
    FROM repository_security_scopes scope
    WHERE NOT EXISTS (
        SELECT 1 FROM repository_access_assignments assignment
        WHERE assignment.security_scope_id = scope.security_scope_id);
    IF empty_scopes > 0 THEN
        RAISE EXCEPTION
            'Repository authorization cutover blocked: % restricted locations have no assignments.',
            empty_scopes USING ERRCODE = '23514';
    END IF;

    SELECT count(*) INTO scopes_without_browse
    FROM repository_security_scopes scope
    WHERE NOT EXISTS (
        SELECT 1
        FROM repository_access_assignments assignment
        JOIN repository_role_permissions role_permission
          ON role_permission.repository_role_id = assignment.repository_role_id
         AND role_permission.permission_code = 'repository.browse'
        WHERE assignment.security_scope_id = scope.security_scope_id
          AND assignment.effect = 'Allow');
    IF scopes_without_browse > 0 THEN
        RAISE EXCEPTION
            'Repository authorization cutover blocked: % restricted locations have no Browse grant.',
            scopes_without_browse USING ERRCODE = '23514';
    END IF;

    SELECT count(*) INTO scopes_without_manager
    FROM repository_security_scopes scope
    WHERE NOT EXISTS (
        SELECT 1
        FROM repository_access_assignments assignment
        JOIN repository_role_permissions role_permission
          ON role_permission.repository_role_id = assignment.repository_role_id
         AND role_permission.permission_code = 'repository.access.manage'
        WHERE assignment.security_scope_id = scope.security_scope_id
          AND assignment.effect = 'Allow');
    IF scopes_without_manager > 0 THEN
        RAISE EXCEPTION
            'Repository authorization cutover blocked: % restricted locations have no access manager.',
            scopes_without_manager USING ERRCODE = '23514';
    END IF;
END
$$;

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
        WHERE folder.tenant_id = requested_tenant_id
          AND folder.room_id = requested_room_id
          AND folder.folder_id = requested_folder_id
        UNION ALL
        SELECT parent.folder_id, parent.parent_folder_id, lineage.depth + 1
        FROM repository_folders parent
        JOIN lineage ON lineage.parent_folder_id = parent.folder_id
        WHERE parent.tenant_id = requested_tenant_id
          AND parent.room_id = requested_room_id
    ), candidates AS (
        SELECT scope.security_scope_id, lineage.depth
        FROM lineage
        JOIN repository_security_scopes scope
          ON scope.tenant_id = requested_tenant_id
         AND scope.room_id = requested_room_id
         AND scope.folder_id = lineage.folder_id
        UNION ALL
        SELECT scope.security_scope_id, 2147483647
        FROM repository_security_scopes scope
        WHERE scope.tenant_id = requested_tenant_id
          AND scope.room_id = requested_room_id
          AND scope.folder_id IS NULL
    )
    SELECT candidate.security_scope_id INTO resolved_scope_id
    FROM candidates candidate
    ORDER BY candidate.depth
    LIMIT 1;

    IF resolved_scope_id IS NULL THEN
        RETURN false;
    END IF;

    IF EXISTS (
        SELECT 1
        FROM repository_access_assignments assignment
        LEFT JOIN repository_groups group_record
          ON group_record.tenant_id = assignment.tenant_id
         AND group_record.group_id = assignment.group_id
         AND group_record.is_active
        WHERE assignment.tenant_id = requested_tenant_id
          AND assignment.security_scope_id = resolved_scope_id
          AND assignment.effect = 'NoAccess'
          AND (
              (assignment.subject_type = 'User' AND assignment.user_id = canonical_user_id)
              OR (assignment.subject_type = 'Group' AND group_record.group_id IS NOT NULL AND (
                  (group_record.source = 'Native' AND EXISTS (
                      SELECT 1 FROM repository_group_memberships membership
                      WHERE membership.tenant_id = requested_tenant_id
                        AND membership.group_id = group_record.group_id
                        AND membership.user_id = canonical_user_id))
                  OR (group_record.source = 'External'
                      AND group_record.external_group_id = ANY(COALESCE(external_group_ids, ARRAY[]::text[])))
              ))
          )) THEN
        RETURN false;
    END IF;

    RETURN EXISTS (
        SELECT 1
        FROM repository_access_assignments assignment
        JOIN repository_roles role_record
          ON role_record.repository_role_id = assignment.repository_role_id
         AND role_record.is_active
        JOIN repository_role_permissions role_permission
          ON role_permission.repository_role_id = role_record.repository_role_id
         AND role_permission.permission_code = requested_permission_code
        LEFT JOIN repository_groups group_record
          ON group_record.tenant_id = assignment.tenant_id
         AND group_record.group_id = assignment.group_id
         AND group_record.is_active
        WHERE assignment.tenant_id = requested_tenant_id
          AND assignment.security_scope_id = resolved_scope_id
          AND assignment.effect = 'Allow'
          AND (
              (assignment.subject_type = 'User' AND assignment.user_id = canonical_user_id)
              OR (assignment.subject_type = 'Group' AND group_record.group_id IS NOT NULL AND (
                  (group_record.source = 'Native' AND EXISTS (
                      SELECT 1 FROM repository_group_memberships membership
                      WHERE membership.tenant_id = requested_tenant_id
                        AND membership.group_id = group_record.group_id
                        AND membership.user_id = canonical_user_id))
                  OR (group_record.source = 'External'
                      AND group_record.external_group_id = ANY(COALESCE(external_group_ids, ARRAY[]::text[])))
              ))
          ));
END;
$$;

CREATE OR REPLACE FUNCTION repository_document_is_readable(
    requested_tenant_id text,
    requested_document_id uuid,
    requested_room_id uuid,
    requested_folder_id uuid,
    canonical_user_id uuid,
    external_group_ids text[],
    user_keys text[],
    role_keys text[],
    profile_keys text[],
    product_eligible boolean)
RETURNS boolean
LANGUAGE sql
STABLE
AS $$
    SELECT product_eligible
       AND repository_has_permission(
           requested_tenant_id, requested_room_id, requested_folder_id,
           canonical_user_id, external_group_ids, 'document.read');
$$;

CREATE OR REPLACE VIEW repository_permission_migration_report AS
SELECT
    tenant.tenant_id,
    (SELECT count(*)
       FROM repository_security_scopes scope
      WHERE scope.tenant_id = tenant.tenant_id) AS restricted_scope_count,
    (SELECT count(*)
       FROM repository_security_scopes scope
      WHERE scope.tenant_id = tenant.tenant_id
        AND scope.folder_id IS NOT NULL) AS restricted_folder_count,
    (SELECT count(*)
       FROM repository_security_scopes scope
      WHERE scope.tenant_id = tenant.tenant_id
        AND NOT EXISTS (
            SELECT 1
            FROM repository_access_assignments assignment
            WHERE assignment.security_scope_id = scope.security_scope_id)) AS empty_restricted_scope_count,
    0::bigint AS active_legacy_document_grant_count,
    (SELECT count(*)
       FROM legacy_document_access_grants_archive archive
      WHERE archive.tenant_id = tenant.tenant_id
        AND archive.disposition = 'PendingReview') AS pending_legacy_document_grant_review_count
FROM tenants tenant;

COMMENT ON FUNCTION repository_has_permission(text, uuid, uuid, uuid, text[], text) IS
    'Final deny-by-default room/folder authorization engine. A configured room scope is required.';
COMMENT ON FUNCTION repository_document_is_readable(text, uuid, uuid, uuid, uuid, text[], text[], text[], text[], boolean) IS
    'Compatibility signature that evaluates document reads exclusively through room/folder authorization.';
COMMENT ON TABLE document_access_grants IS
    'Retired read-only compatibility rows retained for audit and rollback. Runtime authorization never reads this table.';
COMMENT ON TABLE legacy_document_access_grants_archive IS
    'Permanent audit archive of retired document-level ACLs. Runtime authorization never reads this table.';
COMMENT ON VIEW repository_permission_migration_report IS
    'Post-cutover report. Active legacy document grants remain zero; the immutable archive is retained for audit.';
