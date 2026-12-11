ALTER TABLE capture_sessions
    ADD COLUMN scanner_settings_json jsonb NOT NULL DEFAULT '{}'::jsonb;

UPDATE capture_sessions AS session
SET scanner_settings_json = profile.scanner_settings_json
FROM capture_profiles AS profile
WHERE profile.tenant_id = session.tenant_id
  AND profile.profile_id = session.profile_id
  AND session.scanner_settings_json = '{}'::jsonb;

COMMENT ON COLUMN capture_sessions.scanner_settings_json IS
    'Immutable scanner acquisition settings copied from the Capture Profile when the session is created.';
