CREATE TABLE repository_user_list_layouts (
    layout_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    user_id uuid NOT NULL,
    room_id uuid NOT NULL,
    folder_id uuid NULL,
    layout_json jsonb NOT NULL,
    row_version bigint NOT NULL DEFAULT 1 CHECK (row_version > 0),
    updated_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (user_id, tenant_id) REFERENCES users(user_id, tenant_id) ON DELETE CASCADE,
    FOREIGN KEY (room_id, tenant_id) REFERENCES rooms(room_id, tenant_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, room_id, folder_id)
        REFERENCES repository_folders(tenant_id, room_id, folder_id) ON DELETE CASCADE
);

CREATE UNIQUE INDEX ux_repository_user_list_layouts_room
    ON repository_user_list_layouts(tenant_id, user_id, room_id)
    WHERE folder_id IS NULL;

CREATE UNIQUE INDEX ux_repository_user_list_layouts_folder
    ON repository_user_list_layouts(tenant_id, user_id, room_id, folder_id)
    WHERE folder_id IS NOT NULL;

CREATE INDEX ix_repository_user_list_layouts_resolution
    ON repository_user_list_layouts(tenant_id, user_id, room_id, folder_id);

COMMENT ON TABLE repository_user_list_layouts IS
    'Per-user repository list layouts. Folder rows override the closest ancestor; room rows are the root fallback.';
