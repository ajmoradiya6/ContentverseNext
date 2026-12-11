CREATE TABLE notification_events (
    event_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id) ON DELETE CASCADE,
    event_type text NOT NULL,
    actor_user_id text NULL,
    entity_type text NOT NULL,
    entity_id text NOT NULL,
    payload_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    deduplication_key text NOT NULL,
    occurred_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, deduplication_key)
);

CREATE TABLE user_notifications (
    notification_id uuid PRIMARY KEY,
    event_id uuid NOT NULL REFERENCES notification_events(event_id) ON DELETE CASCADE,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id) ON DELETE CASCADE,
    recipient_user_id text NOT NULL,
    room_id uuid NULL REFERENCES rooms(room_id) ON DELETE CASCADE,
    severity text NOT NULL CHECK (severity IN ('Info', 'Attention', 'Urgent')),
    title text NOT NULL,
    message text NOT NULL DEFAULT '',
    action_url text NOT NULL,
    requires_action boolean NOT NULL DEFAULT false,
    read_at timestamptz NULL,
    resolved_at timestamptz NULL,
    dismissed_at timestamptz NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (event_id, recipient_user_id),
    CHECK (length(title) BETWEEN 1 AND 240),
    CHECK (length(message) <= 1000),
    CHECK (action_url ~ '^/[a-zA-Z0-9/_?=&.%-]*$')
);

CREATE INDEX ix_user_notifications_inbox
    ON user_notifications(tenant_id, recipient_user_id, created_at DESC, notification_id DESC)
    WHERE dismissed_at IS NULL;

CREATE INDEX ix_user_notifications_unread
    ON user_notifications(tenant_id, recipient_user_id, created_at DESC)
    WHERE read_at IS NULL AND dismissed_at IS NULL;

CREATE INDEX ix_user_notifications_entity
    ON user_notifications(tenant_id, recipient_user_id, event_id);
