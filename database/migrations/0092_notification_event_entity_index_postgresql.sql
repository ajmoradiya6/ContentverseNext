CREATE INDEX ix_notification_events_entity
    ON notification_events(tenant_id, entity_type, entity_id);
