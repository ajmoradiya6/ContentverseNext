CREATE INDEX ix_audit_events_vendor_feature_usage
    ON audit_events(occurred_at DESC, tenant_id, action, entity_type, entity_id)
    WHERE succeeded;

COMMENT ON INDEX ix_audit_events_vendor_feature_usage IS
    'Supports bounded vendor feature-adoption aggregation without customer content or metadata values.';
