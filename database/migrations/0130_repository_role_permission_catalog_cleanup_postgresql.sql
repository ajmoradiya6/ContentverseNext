-- Keep saved repository roles aligned with the permission catalog exposed by the
-- role editor. Inactive/retired permissions are removed instead of making every
-- later role update fail validation.
DELETE FROM repository_role_permissions role_permission
USING permissions definition
WHERE definition.permission_code = role_permission.permission_code
  AND (
      NOT definition.is_active
      OR NOT (
          definition.permission_code LIKE 'repository.%'
          OR definition.permission_code LIKE 'document.%'
          OR definition.permission_code LIKE 'folder.%'
          OR definition.permission_code LIKE 'forms.%'
          OR definition.permission_code = 'workflow.task.participate'
      )
  );

-- Canonical sign-in resolves tenant-wide Forms permissions from room-level role
-- assignments. These partial indexes keep direct-user and group resolution fast.
CREATE INDEX IF NOT EXISTS ix_repository_access_assignments_user_role_resolution
    ON repository_access_assignments(tenant_id, user_id, repository_role_id)
    WHERE subject_type = 'User' AND effect = 'Allow';

CREATE INDEX IF NOT EXISTS ix_repository_access_assignments_group_role_resolution
    ON repository_access_assignments(tenant_id, group_id, repository_role_id)
    WHERE subject_type = 'Group' AND effect = 'Allow';
