ALTER TABLE user_notifications
    ADD COLUMN recipient_canonical_user_id uuid NULL;

UPDATE user_notifications notification
SET recipient_canonical_user_id = (
    SELECT users.user_id
    FROM users
    LEFT JOIN external_user_identities identity
      ON identity.tenant_id = users.tenant_id
     AND identity.user_id = users.user_id
    WHERE users.tenant_id = notification.tenant_id
      AND (
          users.user_id::text = notification.recipient_user_id
          OR identity.provider_subject = notification.recipient_user_id
          OR lower(users.email) = lower(notification.recipient_user_id)
      )
    ORDER BY CASE
        WHEN users.user_id::text = notification.recipient_user_id THEN 0
        WHEN identity.provider_subject = notification.recipient_user_id THEN 1
        ELSE 2
    END
    LIMIT 1
)
WHERE notification.recipient_canonical_user_id IS NULL;

ALTER TABLE user_notifications
    ADD CONSTRAINT fk_user_notifications_canonical_recipient
        FOREIGN KEY (tenant_id, recipient_canonical_user_id)
        REFERENCES users(tenant_id, user_id)
        ON DELETE CASCADE;

CREATE UNIQUE INDEX ux_user_notifications_event_canonical_recipient
    ON user_notifications(event_id, recipient_canonical_user_id)
    WHERE recipient_canonical_user_id IS NOT NULL;

CREATE INDEX ix_user_notifications_canonical_inbox
    ON user_notifications(tenant_id, recipient_canonical_user_id, created_at DESC, notification_id DESC)
    WHERE dismissed_at IS NULL AND recipient_canonical_user_id IS NOT NULL;

COMMENT ON COLUMN user_notifications.recipient_canonical_user_id IS
    'Stable Contentverse user identity. recipient_user_id remains as the original producer identifier for backward compatibility and diagnostics.';
