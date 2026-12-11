CREATE INDEX IF NOT EXISTS ix_audit_events_power_automate_delivery
    ON audit_events(tenant_id, action, occurred_at, audit_event_id)
    WHERE succeeded = true;

COMMENT ON INDEX ix_audit_events_power_automate_delivery IS
    'Supports ordered, per-tenant Power Automate event delivery cursors without copying governed event payloads into a separate outbox.';
