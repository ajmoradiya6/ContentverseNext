CREATE INDEX ix_user_notifications_dismissed_retention
    ON user_notifications(dismissed_at, notification_id)
    WHERE dismissed_at IS NOT NULL;

CREATE INDEX ix_user_notifications_resolved_retention
    ON user_notifications(resolved_at, notification_id)
    WHERE resolved_at IS NOT NULL;
