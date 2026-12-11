CREATE TABLE capture_profiles (
    profile_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    name text NOT NULL CHECK (length(btrim(name)) BETWEEN 1 AND 120),
    source_kind text NOT NULL CHECK (source_kind IN (
        'DesktopAgent', 'NetworkScanner', 'WatchedFolder', 'Email', 'Api', 'Mobile')),
    room_id uuid NOT NULL,
    folder_id uuid NULL,
    document_type_id uuid NOT NULL,
    workflow_id uuid NULL,
    document_name_pattern text NOT NULL CHECK (length(btrim(document_name_pattern)) BETWEEN 1 AND 255),
    default_metadata_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    scanner_settings_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    automatic_processing_threshold numeric(5,4) NOT NULL DEFAULT 0.9500
        CHECK (automatic_processing_threshold BETWEEN 0.5000 AND 1.0000),
    is_enabled boolean NOT NULL DEFAULT true,
    row_version bigint NOT NULL DEFAULT 1,
    created_by text NOT NULL,
    updated_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, room_id) REFERENCES rooms(tenant_id, room_id),
    FOREIGN KEY (tenant_id, room_id, folder_id)
        REFERENCES repository_folders(tenant_id, room_id, folder_id),
    FOREIGN KEY (tenant_id, document_type_id)
        REFERENCES document_types(tenant_id, document_type_id),
    FOREIGN KEY (tenant_id, workflow_id)
        REFERENCES workflows(tenant_id, workflow_id),
    UNIQUE (tenant_id, profile_id),
    UNIQUE (tenant_id, name)
);

CREATE TABLE capture_sessions (
    session_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    profile_id uuid NOT NULL,
    source_kind text NOT NULL,
    room_id uuid NOT NULL,
    folder_id uuid NULL,
    document_type_id uuid NOT NULL,
    document_type_row_version bigint NOT NULL,
    workflow_id uuid NULL,
    workflow_version_number integer NULL,
    document_name_pattern text NOT NULL,
    default_metadata_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    automatic_processing_threshold numeric(5,4) NOT NULL
        CHECK (automatic_processing_threshold BETWEEN 0.5000 AND 1.0000),
    initiated_by text NOT NULL,
    agent_token_hash text NOT NULL CHECK (length(agent_token_hash) = 64),
    status text NOT NULL DEFAULT 'Open'
        CHECK (status IN ('Open', 'Queued', 'Processing', 'NeedsReview', 'Completed', 'Failed', 'Expired')),
    expected_page_count integer NULL CHECK (expected_page_count BETWEEN 1 AND 10000),
    page_count integer NOT NULL DEFAULT 0 CHECK (page_count BETWEEN 0 AND 10000),
    total_bytes bigint NOT NULL DEFAULT 0 CHECK (total_bytes >= 0),
    document_id uuid NULL,
    failure_code text NULL,
    failure_message text NULL,
    automation_confidence numeric(5,4) NULL CHECK (automation_confidence BETWEEN 0.0000 AND 1.0000),
    automation_result_json jsonb NULL,
    review_approved boolean NOT NULL DEFAULT false,
    expires_at timestamptz NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    completed_at timestamptz NULL,
    FOREIGN KEY (tenant_id, profile_id) REFERENCES capture_profiles(tenant_id, profile_id),
    FOREIGN KEY (tenant_id, room_id) REFERENCES rooms(tenant_id, room_id),
    FOREIGN KEY (tenant_id, room_id, folder_id)
        REFERENCES repository_folders(tenant_id, room_id, folder_id),
    FOREIGN KEY (tenant_id, document_type_id) REFERENCES document_types(tenant_id, document_type_id),
    FOREIGN KEY (workflow_id, workflow_version_number)
        REFERENCES workflow_versions(workflow_id, version_number),
    FOREIGN KEY (tenant_id, document_id) REFERENCES documents(tenant_id, document_id),
    UNIQUE (tenant_id, session_id),
    CHECK ((workflow_id IS NULL AND workflow_version_number IS NULL)
        OR (workflow_id IS NOT NULL AND workflow_version_number IS NOT NULL))
);

CREATE TABLE capture_pages (
    page_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    session_id uuid NOT NULL,
    ordinal integer NOT NULL CHECK (ordinal BETWEEN 1 AND 10000),
    file_name text NOT NULL CHECK (length(btrim(file_name)) BETWEEN 1 AND 512),
    media_type text NOT NULL CHECK (length(btrim(media_type)) BETWEEN 1 AND 255),
    storage_id text NOT NULL,
    object_key text NOT NULL,
    encryption_key_id text NOT NULL,
    plaintext_size_bytes bigint NOT NULL CHECK (plaintext_size_bytes > 0),
    ciphertext_size_bytes bigint NOT NULL CHECK (ciphertext_size_bytes > 0),
    plaintext_sha256 text NOT NULL CHECK (length(plaintext_sha256) = 64),
    captured_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, session_id) REFERENCES capture_sessions(tenant_id, session_id) ON DELETE CASCADE,
    UNIQUE (tenant_id, session_id, ordinal),
    UNIQUE (tenant_id, object_key)
);

CREATE TABLE capture_document_candidates (
    candidate_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    session_id uuid NOT NULL,
    ordinal integer NOT NULL CHECK (ordinal BETWEEN 1 AND 10000),
    page_ordinals integer[] NOT NULL CHECK (cardinality(page_ordinals) > 0),
    separator_page_ordinal integer NULL CHECK (separator_page_ordinal BETWEEN 1 AND 10000),
    directives_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    confidence numeric(5,4) NOT NULL CHECK (confidence BETWEEN 0.0000 AND 1.0000),
    extracted_metadata_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    metadata_overrides_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    extraction_confidence numeric(5,4) NULL CHECK (extraction_confidence BETWEEN 0.0000 AND 1.0000),
    extraction_result_json jsonb NULL,
    status text NOT NULL DEFAULT 'Detected'
        CHECK (status IN ('Detected', 'Completed', 'NeedsReview')),
    document_id uuid NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, session_id)
        REFERENCES capture_sessions(tenant_id, session_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, document_id) REFERENCES documents(tenant_id, document_id),
    UNIQUE (tenant_id, session_id, ordinal),
    UNIQUE (tenant_id, document_id)
);

CREATE INDEX ix_capture_profiles_tenant_enabled
    ON capture_profiles(tenant_id, is_enabled, name);

CREATE INDEX ix_capture_sessions_operations
    ON capture_sessions(tenant_id, status, created_at);

CREATE INDEX ix_capture_sessions_expiry
    ON capture_sessions(status, expires_at)
    WHERE status = 'Open';

CREATE INDEX ix_capture_pages_session
    ON capture_pages(tenant_id, session_id, ordinal);

CREATE INDEX ix_capture_candidates_session
    ON capture_document_candidates(tenant_id, session_id, ordinal);

CREATE INDEX ix_document_versions_capture_comment
    ON document_versions(tenant_id, comment)
    WHERE state = 'Committed' AND comment LIKE 'Created automatically from capture session %';

COMMENT ON TABLE capture_profiles IS
    'Tenant-governed, platform-independent capture destinations and scanner defaults.';
COMMENT ON TABLE capture_sessions IS
    'Short-lived capture authorization and immutable document-governance snapshot.';
COMMENT ON TABLE capture_pages IS
    'Ordered encrypted staging objects. Final documents are committed only through the governed document service.';
COMMENT ON TABLE capture_document_candidates IS
    'Durable separator-derived document candidates; separator pages are excluded from page_ordinals.';
