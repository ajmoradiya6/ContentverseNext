CREATE TABLE repository_access_governance_policies (
    tenant_id text PRIMARY KEY REFERENCES tenants(tenant_id) ON DELETE CASCADE,
    default_maximum_duration_days integer NOT NULL DEFAULT 90
        CHECK (default_maximum_duration_days BETWEEN 1 AND 365),
    role_maximum_duration_days_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    require_decision_note boolean NOT NULL DEFAULT false,
    review_interval_days integer NOT NULL DEFAULT 90
        CHECK (review_interval_days BETWEEN 1 AND 365),
    reminder_days integer NOT NULL DEFAULT 7
        CHECK (reminder_days BETWEEN 1 AND 90),
    escalation_days integer NOT NULL DEFAULT 3
        CHECK (escalation_days BETWEEN 1 AND 90),
    notify_administrators boolean NOT NULL DEFAULT true,
    reviewer_user_ids uuid[] NOT NULL DEFAULT ARRAY[]::uuid[],
    row_version bigint NOT NULL DEFAULT 1 CHECK (row_version > 0),
    updated_by text NOT NULL DEFAULT 'system',
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    CHECK (jsonb_typeof(role_maximum_duration_days_json) = 'object')
);

INSERT INTO repository_access_governance_policies (tenant_id, reviewer_user_ids)
SELECT tenant.tenant_id,
       COALESCE((
           SELECT array_agg(membership.user_id ORDER BY membership.user_id)
           FROM saas_memberships membership
           WHERE membership.tenant_id = tenant.tenant_id
             AND membership.status = 'Active' AND membership.is_tenant_administrator
       ), ARRAY[]::uuid[])
FROM tenants tenant
ON CONFLICT (tenant_id) DO NOTHING;

CREATE INDEX ix_repository_governance_policy_reviewers
    ON repository_access_governance_policies USING gin (reviewer_user_ids);

DROP INDEX IF EXISTS ix_audit_events_repository_permission_history;
CREATE INDEX ix_audit_events_repository_permission_history
    ON audit_events (tenant_id, occurred_at DESC, audit_event_id DESC)
    WHERE action IN (
        'repository_role.saved', 'repository_group.saved', 'repository_access.changed',
        'repository_access.inherited', 'repository_permission.report_exported',
        'repository_access.requested', 'repository_access_request.decided',
        'repository_access_grant.reviewed', 'repository_governance_policy.saved');

COMMENT ON TABLE repository_access_governance_policies IS
    'Deployment-neutral approval, duration, review, reminder, and escalation policy for repository access.';
