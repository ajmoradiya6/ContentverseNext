ALTER TABLE repository_access_governance_policies
    ADD COLUMN sensitive_role_codes text[] NOT NULL DEFAULT ARRAY[]::text[];

ALTER TABLE repository_approval_scopes
    ADD COLUMN require_second_approval boolean NOT NULL DEFAULT false;

ALTER TABLE repository_access_requests
    ADD COLUMN required_approval_steps integer NOT NULL DEFAULT 1
        CHECK (required_approval_steps IN (1, 2)),
    ADD COLUMN completed_approval_steps integer NOT NULL DEFAULT 0
        CHECK (completed_approval_steps BETWEEN 0 AND 2),
    ADD COLUMN first_approved_by_user_id uuid NULL,
    ADD COLUMN first_approved_by text NULL,
    ADD COLUMN first_approved_at timestamptz NULL,
    ADD COLUMN first_approval_note text NULL,
    ADD FOREIGN KEY (tenant_id, first_approved_by_user_id)
        REFERENCES users(tenant_id, user_id) ON DELETE RESTRICT,
    ADD CHECK (completed_approval_steps <= required_approval_steps),
    ADD CHECK (
        (required_approval_steps = 1 AND first_approved_by_user_id IS NULL AND first_approved_at IS NULL)
        OR (required_approval_steps = 2 AND completed_approval_steps = 0
            AND first_approved_by_user_id IS NULL AND first_approved_at IS NULL)
        OR (required_approval_steps = 2 AND completed_approval_steps >= 1
            AND first_approved_by_user_id IS NOT NULL AND first_approved_at IS NOT NULL)
    );

UPDATE repository_access_requests
SET completed_approval_steps = 1
WHERE status = 'Approved';

CREATE INDEX ix_repository_access_requests_approval_stage
    ON repository_access_requests(tenant_id, status, completed_approval_steps, required_approval_steps, requested_at)
    WHERE status = 'Pending';

COMMENT ON COLUMN repository_access_governance_policies.sensitive_role_codes IS
    'Role codes requiring delegated owner approval followed by an independent governance review.';
COMMENT ON COLUMN repository_approval_scopes.require_second_approval IS
    'When true, every request at this scope requires an independent second approval regardless of role.';
