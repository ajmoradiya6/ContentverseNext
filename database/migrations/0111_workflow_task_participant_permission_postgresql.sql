INSERT INTO permissions (
    permission_code, display_name, description, required_feature_code)
VALUES (
    'workflow.task.participate',
    'Participate in workflow tasks',
    'Receive workflow tasks and obtain temporary access to their assigned documents while the task is active.',
    'repository.documents')
ON CONFLICT (permission_code) DO UPDATE SET
    display_name = EXCLUDED.display_name,
    description = EXCLUDED.description,
    required_feature_code = EXCLUDED.required_feature_code,
    is_active = true,
    updated_at = now();

INSERT INTO access_profile_permissions (
    access_profile_id, permission_code, created_at)
SELECT DISTINCT profile.access_profile_id, 'workflow.task.participate', now()
FROM access_profiles profile
JOIN access_profile_permissions existing
  ON existing.access_profile_id = profile.access_profile_id
WHERE profile.is_active
  AND existing.permission_code IN ('documents.manage', 'platform.tenant-admin')
ON CONFLICT (access_profile_id, permission_code) DO NOTHING;
