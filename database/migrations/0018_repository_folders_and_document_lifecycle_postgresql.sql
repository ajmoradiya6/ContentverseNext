CREATE TABLE repository_folders (
    folder_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    room_id uuid NOT NULL,
    parent_folder_id uuid NULL,
    name text NOT NULL CHECK (length(btrim(name)) BETWEEN 1 AND 255),
    status text NOT NULL DEFAULT 'Active' CHECK (status IN ('Active', 'Archived')),
    created_by text NOT NULL,
    row_version bigint NOT NULL DEFAULT 1,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, room_id) REFERENCES rooms(tenant_id, room_id),
    FOREIGN KEY (tenant_id, room_id, parent_folder_id)
        REFERENCES repository_folders(tenant_id, room_id, folder_id),
    UNIQUE (tenant_id, room_id, folder_id)
);

CREATE UNIQUE INDEX uq_repository_folders_active_name
    ON repository_folders (
        tenant_id,
        room_id,
        COALESCE(parent_folder_id, '00000000-0000-0000-0000-000000000000'::uuid),
        lower(name)
    )
    WHERE status = 'Active';

CREATE INDEX ix_repository_folders_navigation
    ON repository_folders(tenant_id, room_id, parent_folder_id, status, name);

ALTER TABLE documents
    ADD COLUMN folder_id uuid NULL,
    DROP CONSTRAINT IF EXISTS documents_status_check,
    ADD CONSTRAINT documents_status_check
        CHECK (status IN ('Active', 'Archived', 'Deleted', 'Migrating', 'Quarantined')),
    ADD CONSTRAINT fk_documents_folder
        FOREIGN KEY (tenant_id, room_id, folder_id)
        REFERENCES repository_folders(tenant_id, room_id, folder_id);

CREATE INDEX ix_documents_folder_navigation
    ON documents(tenant_id, room_id, folder_id, status, name);

COMMENT ON TABLE repository_folders IS
    'Room-scoped metadata hierarchy. Document content remains in immutable encrypted storage objects.';
COMMENT ON COLUMN documents.folder_id IS
    'Optional repository folder. NULL represents the root of the room.';
