ALTER TABLE capture_profiles
    ADD COLUMN destination_path_pattern text NULL
        CHECK (destination_path_pattern IS NULL OR length(destination_path_pattern) BETWEEN 1 AND 1000);

ALTER TABLE capture_sessions
    ADD COLUMN destination_path_pattern text NULL
        CHECK (destination_path_pattern IS NULL OR length(destination_path_pattern) BETWEEN 1 AND 1000);

COMMENT ON COLUMN capture_profiles.destination_path_pattern IS
    'Optional repository folder path relative to folder_id. Document Type field placeholders are resolved after metadata validation.';
COMMENT ON COLUMN capture_sessions.destination_path_pattern IS
    'Immutable destination path pattern snapshot used by the capture worker.';
