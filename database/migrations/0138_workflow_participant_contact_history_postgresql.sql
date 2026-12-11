CREATE TABLE workflow_participant_contact_history (
    contact_history_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    participant_id uuid NOT NULL,
    contact_point_id uuid NOT NULL,
    workflow_instance_id uuid NULL,
    node_id uuid NULL,
    actor_id text NOT NULL,
    action text NOT NULL CHECK (action IN ('Created', 'Updated', 'Deactivated')),
    channel text NOT NULL CHECK (channel IN ('Email', 'Sms')),
    value_hash text NOT NULL CHECK (value_hash ~ '^[0-9a-f]{64}$'),
    is_primary boolean NOT NULL,
    verification_status text NOT NULL CHECK (
        verification_status IN ('Unverified', 'Pending', 'Verified', 'Failed', 'Expired')),
    contact_row_version bigint NOT NULL CHECK (contact_row_version > 0),
    occurred_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, participant_id)
        REFERENCES workflow_document_participants(tenant_id, participant_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, workflow_instance_id)
        REFERENCES workflow_instances(tenant_id, workflow_instance_id) ON DELETE CASCADE
);

INSERT INTO workflow_participant_contact_history (
    contact_history_id, tenant_id, participant_id, contact_point_id,
    workflow_instance_id, node_id, actor_id, action, channel, value_hash,
    is_primary, verification_status, contact_row_version, occurred_at)
SELECT gen_random_uuid(), contact.tenant_id, contact.participant_id,
       contact.contact_point_id, participant.workflow_instance_id, NULL,
       'migration-0138', 'Created', contact.channel, contact.value_hash,
       contact.is_primary, contact.verification_status, contact.row_version,
       contact.created_at
FROM workflow_participant_contact_points contact
JOIN workflow_document_participants participant
  ON participant.tenant_id = contact.tenant_id
 AND participant.participant_id = contact.participant_id;

CREATE INDEX ix_workflow_participant_contact_history_participant
    ON workflow_participant_contact_history(
        tenant_id, participant_id, occurred_at DESC, contact_history_id DESC);

CREATE INDEX ix_workflow_participant_contact_history_contact
    ON workflow_participant_contact_history(
        tenant_id, contact_point_id, contact_row_version DESC);
