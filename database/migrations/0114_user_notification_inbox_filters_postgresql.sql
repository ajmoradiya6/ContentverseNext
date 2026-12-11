CREATE INDEX ix_user_notifications_action_required
    ON user_notifications(tenant_id, recipient_user_id, created_at DESC, notification_id DESC)
    WHERE dismissed_at IS NULL AND requires_action = true AND resolved_at IS NULL;

CREATE INDEX ix_user_notifications_canonical_action_required
    ON user_notifications(tenant_id, recipient_canonical_user_id, created_at DESC, notification_id DESC)
    WHERE dismissed_at IS NULL
      AND requires_action = true
      AND resolved_at IS NULL
      AND recipient_canonical_user_id IS NOT NULL;
