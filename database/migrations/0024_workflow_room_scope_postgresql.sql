ALTER TABLE workflow_versions
    ADD COLUMN room_scope text NOT NULL DEFAULT 'AllRooms'
        CHECK (room_scope IN ('OrganizationTemplate', 'AllRooms', 'SelectedRooms'));

CREATE TABLE workflow_version_rooms (
    workflow_id uuid NOT NULL,
    version_number integer NOT NULL,
    room_id uuid NOT NULL REFERENCES rooms(room_id),
    PRIMARY KEY (workflow_id, version_number, room_id),
    FOREIGN KEY (workflow_id, version_number)
        REFERENCES workflow_versions(workflow_id, version_number) ON DELETE CASCADE
);

CREATE INDEX ix_workflow_version_rooms_room
    ON workflow_version_rooms(room_id, workflow_id, version_number);
