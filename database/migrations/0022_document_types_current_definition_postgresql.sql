ALTER TABLE document_types
    ADD COLUMN name text NULL,
    ADD COLUMN description text NULL,
    ADD COLUMN icon_key text NULL,
    ADD COLUMN room_scope text NULL,
    ADD COLUMN naming_pattern text NULL,
    ADD COLUMN allow_multiple_files boolean NULL,
    ADD COLUMN maximum_document_size_bytes bigint NULL,
    ADD COLUMN default_workflow_id uuid NULL;

UPDATE document_types AS type
SET name = version.name,
    description = version.description,
    icon_key = version.icon_key,
    room_scope = version.room_scope,
    naming_pattern = version.naming_pattern,
    allow_multiple_files = version.allow_multiple_files,
    maximum_document_size_bytes = version.maximum_document_size_bytes,
    default_workflow_id = version.default_workflow_id
FROM document_type_versions AS version
WHERE version.document_type_id = type.document_type_id
  AND version.version_number = COALESCE(type.draft_version, type.active_version);

ALTER TABLE document_types
    ALTER COLUMN name SET NOT NULL,
    ALTER COLUMN room_scope SET NOT NULL,
    ALTER COLUMN allow_multiple_files SET NOT NULL,
    ALTER COLUMN allow_multiple_files SET DEFAULT true,
    ADD CONSTRAINT ck_document_types_name
        CHECK (length(btrim(name)) BETWEEN 1 AND 160),
    ADD CONSTRAINT ck_document_types_room_scope
        CHECK (room_scope IN ('OrganizationTemplate', 'AllRooms', 'SelectedRooms')),
    ADD CONSTRAINT ck_document_types_maximum_size
        CHECK (maximum_document_size_bytes > 0);

CREATE TABLE document_type_fields_current (
    document_type_id uuid NOT NULL REFERENCES document_types(document_type_id) ON DELETE CASCADE,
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
    PRIMARY KEY (document_type_id, field_id),
    UNIQUE (document_type_id, field_key),
    UNIQUE (document_type_id, ordinal)
);

INSERT INTO document_type_fields_current (
    document_type_id, field_id, field_key, label, field_type, ordinal,
    is_required, is_searchable, is_sensitive, uniqueness_scope, default_value,
    options_json, help_text, is_retired)
SELECT field.document_type_id, field.field_id, field.field_key, field.label,
       field.field_type, field.ordinal, field.is_required, field.is_searchable,
       field.is_sensitive, field.uniqueness_scope, field.default_value,
       field.options_json, field.help_text, field.is_retired
FROM document_type_fields AS field
JOIN document_types AS type ON type.document_type_id = field.document_type_id
WHERE field.version_number = COALESCE(type.draft_version, type.active_version);

CREATE TABLE document_type_rooms_current (
    document_type_id uuid NOT NULL REFERENCES document_types(document_type_id) ON DELETE CASCADE,
    room_id uuid NOT NULL REFERENCES rooms(room_id),
    PRIMARY KEY (document_type_id, room_id)
);

INSERT INTO document_type_rooms_current (document_type_id, room_id)
SELECT room.document_type_id, room.room_id
FROM document_type_rooms AS room
JOIN document_types AS type ON type.document_type_id = room.document_type_id
WHERE room.version_number = COALESCE(type.draft_version, type.active_version);

DROP TABLE document_type_rooms;
DROP TABLE document_type_fields;
DROP TABLE document_type_versions;

ALTER TABLE document_type_fields_current RENAME TO document_type_fields;
ALTER TABLE document_type_rooms_current RENAME TO document_type_rooms;

ALTER TABLE document_types
    DROP COLUMN active_version,
    DROP COLUMN draft_version;

CREATE INDEX ix_document_type_fields_searchable
    ON document_type_fields(document_type_id, ordinal)
    WHERE is_retired = false;

CREATE INDEX ix_document_type_rooms_room
    ON document_type_rooms(room_id, document_type_id);
