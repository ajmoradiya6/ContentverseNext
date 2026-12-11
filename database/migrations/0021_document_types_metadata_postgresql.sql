CREATE TABLE document_types (
    document_type_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    type_code text NOT NULL CHECK (length(btrim(type_code)) BETWEEN 1 AND 80),
    lifecycle_status text NOT NULL DEFAULT 'DraftOnly'
        CHECK (lifecycle_status IN ('DraftOnly', 'Active', 'Archived')),
    active_version integer NULL CHECK (active_version > 0),
    draft_version integer NULL CHECK (draft_version > 0),
    row_version bigint NOT NULL DEFAULT 1,
    created_by text NOT NULL,
    updated_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, type_code),
    UNIQUE (tenant_id, document_type_id)
);

CREATE TABLE document_type_versions (
    document_type_id uuid NOT NULL REFERENCES document_types(document_type_id) ON DELETE CASCADE,
    version_number integer NOT NULL CHECK (version_number > 0),
    version_status text NOT NULL CHECK (version_status IN ('Draft', 'Active', 'Superseded')),
    name text NOT NULL CHECK (length(btrim(name)) BETWEEN 1 AND 160),
    description text NULL,
    icon_key text NULL,
    room_scope text NOT NULL CHECK (room_scope IN ('OrganizationTemplate', 'AllRooms', 'SelectedRooms')),
    naming_pattern text NULL,
    allow_multiple_files boolean NOT NULL DEFAULT true,
    maximum_document_size_bytes bigint NULL CHECK (maximum_document_size_bytes > 0),
    default_workflow_id uuid NULL,
    created_by text NOT NULL,
    updated_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (document_type_id, version_number)
);

CREATE TABLE document_type_fields (
    document_type_id uuid NOT NULL,
    version_number integer NOT NULL,
    field_id uuid NOT NULL,
    field_key text NOT NULL CHECK (length(btrim(field_key)) BETWEEN 1 AND 80),
    label text NOT NULL CHECK (length(btrim(label)) BETWEEN 1 AND 160),
    field_type text NOT NULL CHECK (field_type IN (
        'Text', 'MultilineText', 'Number', 'Currency', 'Date', 'DateTime',
        'Select', 'MultiSelect', 'Checkbox', 'Email', 'User', 'AutoSequence')),
    ordinal integer NOT NULL CHECK (ordinal >= 0),
    is_required boolean NOT NULL DEFAULT false,
    is_searchable boolean NOT NULL DEFAULT true,
    is_sensitive boolean NOT NULL DEFAULT false,
    uniqueness_scope text NOT NULL DEFAULT 'None'
        CHECK (uniqueness_scope IN ('None', 'Tenant', 'Room')),
    default_value text NULL,
    options_json jsonb NOT NULL DEFAULT '[]'::jsonb,
    help_text text NULL,
    is_retired boolean NOT NULL DEFAULT false,
    PRIMARY KEY (document_type_id, version_number, field_id),
    FOREIGN KEY (document_type_id, version_number)
        REFERENCES document_type_versions(document_type_id, version_number) ON DELETE CASCADE,
    UNIQUE (document_type_id, version_number, field_key),
    UNIQUE (document_type_id, version_number, ordinal)
);

CREATE TABLE document_type_rooms (
    document_type_id uuid NOT NULL,
    version_number integer NOT NULL,
    room_id uuid NOT NULL REFERENCES rooms(room_id),
    PRIMARY KEY (document_type_id, version_number, room_id),
    FOREIGN KEY (document_type_id, version_number)
        REFERENCES document_type_versions(document_type_id, version_number) ON DELETE CASCADE
);

CREATE INDEX ix_document_types_tenant_status
    ON document_types(tenant_id, lifecycle_status, updated_at DESC);

CREATE INDEX ix_document_type_fields_searchable
    ON document_type_fields(document_type_id, version_number, ordinal)
    WHERE is_retired = false;

CREATE INDEX ix_document_type_rooms_room
    ON document_type_rooms(room_id, document_type_id);
