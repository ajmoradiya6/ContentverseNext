DROP INDEX IF EXISTS ix_audit_events_repository_permission_history;
CREATE INDEX ix_audit_events_repository_permission_history
    ON audit_events(tenant_id, occurred_at DESC, audit_event_id DESC)
    WHERE action IN (
        'repository_role.saved', 'repository_group.saved', 'repository_access.changed',
        'repository_access.inherited', 'repository_permission.report_exported',
        'repository_permission.simulated', 'repository_access.requested',
        'repository_access_request.decided', 'repository_access_grant.reviewed',
        'repository_governance_policy.saved', 'repository_approval_delegation.saved',
        'repository_approval_delegation.inherited', 'repository_access_certification.created',
        'repository_access_certification.item_decided', 'repository_access_certification.report_exported',
        'repository_access_certification_template.saved', 'repository_access_certification.bulk_attested',
        'repository_access_certification.cancelled', 'repository_access_certification.reviewers_saved',
        'repository_access_risk.scanned', 'repository_access_risk.triaged',
        'repository_access_risk.remediated'
    );

COMMENT ON INDEX ix_audit_events_repository_permission_history IS
    'Administrative repository-permission changes, reports, and non-mutating simulation evidence.';
