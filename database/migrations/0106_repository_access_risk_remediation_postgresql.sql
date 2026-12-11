ALTER TABLE repository_access_risk_findings
    ADD COLUMN remediation_action text NULL CHECK (
        remediation_action IS NULL OR remediation_action IN ('Revoke', 'MoveToGroup', 'StartCertification')),
    ADD COLUMN remediated_by text NULL,
    ADD COLUMN remediated_at timestamptz NULL;

DROP INDEX IF EXISTS ix_audit_events_repository_permission_history;
CREATE INDEX ix_audit_events_repository_permission_history
    ON audit_events(tenant_id, occurred_at DESC, audit_event_id DESC)
    WHERE action IN (
        'repository_role.saved', 'repository_group.saved', 'repository_access.changed',
        'repository_access.inherited', 'repository_permission.report_exported',
        'repository_access.requested', 'repository_access_request.decided',
        'repository_access_grant.reviewed', 'repository_governance_policy.saved',
        'repository_approval_delegation.saved', 'repository_approval_delegation.inherited',
        'repository_access_certification.created', 'repository_access_certification.item_decided',
        'repository_access_certification.report_exported',
        'repository_access_certification_template.saved', 'repository_access_certification.bulk_attested',
        'repository_access_risk.scanned', 'repository_access_risk.triaged',
        'repository_access_risk.remediated'
    );

COMMENT ON COLUMN repository_access_risk_findings.remediation_action IS
    'Last guided remediation selected by an administrator; finding evidence remains after the source access changes.';
