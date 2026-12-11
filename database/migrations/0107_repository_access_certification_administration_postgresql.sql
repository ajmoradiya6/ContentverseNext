ALTER TABLE repository_access_certification_campaigns
    ADD COLUMN reviewer_user_ids uuid[] NOT NULL DEFAULT ARRAY[]::uuid[],
    ADD COLUMN cancelled_by text NULL,
    ADD COLUMN cancelled_at timestamptz NULL,
    ADD COLUMN cancellation_note text NULL,
    ADD CONSTRAINT ck_repository_certification_cancellation CHECK (
        (status = 'Cancelled' AND cancelled_at IS NOT NULL AND length(btrim(cancellation_note)) >= 5)
        OR status <> 'Cancelled');

CREATE INDEX ix_repository_certification_campaign_reviewers
    ON repository_access_certification_campaigns USING gin(reviewer_user_ids);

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
        'repository_access_certification.cancelled', 'repository_access_certification.reviewers_saved',
        'repository_access_risk.scanned', 'repository_access_risk.triaged',
        'repository_access_risk.remediated'
    );

COMMENT ON COLUMN repository_access_certification_campaigns.reviewer_user_ids IS
    'Optional explicit campaign reviewers; an empty array inherits delegated room/folder approvers.';
