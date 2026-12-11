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
        RETURN true;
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
           canonical_user_id, external_group_ids, 'document.read')
       AND NOT EXISTS (
           SELECT 1 FROM document_access_grants denied
           WHERE denied.tenant_id = requested_tenant_id
             AND denied.document_id = requested_document_id
             AND denied.effect = 'Deny'
             AND (
                 (denied.subject_type = 'User' AND denied.subject_key = ANY(user_keys)) OR
                 (denied.subject_type = 'Role' AND denied.subject_key = ANY(role_keys)) OR
                 (denied.subject_type = 'AccessProfile' AND denied.subject_key = ANY(profile_keys))))
       AND (
           NOT EXISTS (
               SELECT 1 FROM document_access_grants scoped
               WHERE scoped.tenant_id = requested_tenant_id
                 AND scoped.document_id = requested_document_id)
           OR EXISTS (
               SELECT 1 FROM document_access_grants allowed
               WHERE allowed.tenant_id = requested_tenant_id
                 AND allowed.document_id = requested_document_id
                 AND allowed.effect = 'Allow'
                 AND (
                     (allowed.subject_type = 'User' AND allowed.subject_key = ANY(user_keys)) OR
                     (allowed.subject_type = 'Role' AND allowed.subject_key = ANY(role_keys)) OR
                     (allowed.subject_type = 'AccessProfile' AND allowed.subject_key = ANY(profile_keys)))));
$$;

COMMENT ON FUNCTION repository_has_permission(text, uuid, uuid, uuid, text[], text) IS
    'Resolves the nearest room/folder security scope and evaluates group-first repository permissions.';
COMMENT ON FUNCTION repository_document_is_readable(text, uuid, uuid, uuid, uuid, text[], text[], text[], text[], boolean) IS
    'Combines product entitlement, repository ACL inheritance, and legacy per-document grants before pagination.';
