CREATE INDEX IF NOT EXISTS ix_audit_events_repository_permission_history
    ON audit_events (tenant_id, occurred_at DESC, audit_event_id DESC)
    WHERE action IN (
        'repository_role.saved',
        'repository_group.saved',
        'repository_access.changed',
        'repository_access.inherited',
        'repository_permission.report_exported'
    );
