CREATE TABLE email_notification_jobs (
    notification_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    room_id uuid NULL REFERENCES rooms(room_id),
    requested_by_user_id text NOT NULL,
    idempotency_key text NULL,
    correlation_id text NULL,
    to_addresses_json jsonb NOT NULL,
    cc_addresses_json jsonb NOT NULL DEFAULT '[]'::jsonb,
    bcc_addresses_json jsonb NOT NULL DEFAULT '[]'::jsonb,
    subject text NOT NULL,
    body text NOT NULL,
    body_format text NOT NULL CHECK (body_format IN ('PlainText', 'Html')),
    status text NOT NULL DEFAULT 'Queued' CHECK (status IN ('Queued', 'Processing', 'RetryScheduled', 'Succeeded', 'DeadLettered')),
    attempts integer NOT NULL DEFAULT 0 CHECK (attempts >= 0),
    max_attempts integer NOT NULL DEFAULT 5 CHECK (max_attempts BETWEEN 1 AND 20),
    available_at timestamptz NOT NULL DEFAULT now(),
    locked_at timestamptz NULL,
    locked_by text NULL,
    last_error_code text NULL,
    last_error_message text NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    sent_at timestamptz NULL,
    CHECK (jsonb_typeof(to_addresses_json) = 'array' AND jsonb_array_length(to_addresses_json) > 0),
    CHECK (jsonb_typeof(cc_addresses_json) = 'array'),
    CHECK (jsonb_typeof(bcc_addresses_json) = 'array')
);

CREATE UNIQUE INDEX ux_email_notification_jobs_idempotency
    ON email_notification_jobs(tenant_id, idempotency_key)
    WHERE idempotency_key IS NOT NULL;

CREATE INDEX ix_email_notification_jobs_dequeue
    ON email_notification_jobs(status, available_at, created_at)
    WHERE status IN ('Queued', 'RetryScheduled', 'Processing');

CREATE INDEX ix_email_notification_jobs_tenant_created
    ON email_notification_jobs(tenant_id, created_at DESC);

CREATE TABLE email_notification_attachments (
    notification_id uuid NOT NULL REFERENCES email_notification_jobs(notification_id) ON DELETE CASCADE,
    attachment_id uuid NOT NULL,
    object_key text NOT NULL,
    file_name text NOT NULL,
    content_type text NOT NULL,
    size_bytes bigint NOT NULL CHECK (size_bytes >= 0),
    PRIMARY KEY (notification_id, attachment_id)
);

CREATE OR REPLACE FUNCTION notify_contentverse_room_email_assignment_changed()
RETURNS trigger AS $$
DECLARE
    changed_tenant_id text;
BEGIN
    SELECT tenant_id INTO changed_tenant_id FROM rooms WHERE room_id = NEW.room_id;
    PERFORM pg_notify(
        'contentverse_configuration_changed',
        json_build_object(
            'table', TG_TABLE_NAME,
            'tenantId', changed_tenant_id,
            'changedAt', now()
        )::text
    );
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER room_email_profile_assignments_changed
AFTER INSERT OR UPDATE ON room_email_profile_assignments
FOR EACH ROW EXECUTE FUNCTION notify_contentverse_room_email_assignment_changed();
