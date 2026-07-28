CREATE TABLE saas_subscriptions (
    tenant_id text PRIMARY KEY REFERENCES tenants(tenant_id),
    plan_code text NOT NULL,
    administrator_profile_id uuid NOT NULL,
    purchased_seats integer NOT NULL CHECK (purchased_seats > 0),
    status text NOT NULL CHECK (status IN ('Trialing', 'Active', 'PastDue', 'Suspended', 'Cancelled')),
    source text NOT NULL CHECK (source = 'SaasControlPlane'),
    external_subscription_id text NULL,
    current_period_starts_at timestamptz NOT NULL,
    current_period_ends_at timestamptz NULL,
    version bigint NOT NULL DEFAULT 1 CHECK (version > 0),
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, plan_code)
        REFERENCES tenant_plan_entitlements(tenant_id, plan_code),
    FOREIGN KEY (tenant_id, administrator_profile_id)
        REFERENCES access_profiles(tenant_id, access_profile_id),
    CHECK (current_period_ends_at IS NULL OR current_period_ends_at > current_period_starts_at)
);

CREATE TABLE saas_access_roles (
    tenant_id text NOT NULL REFERENCES saas_subscriptions(tenant_id) ON DELETE CASCADE,
    role_code text NOT NULL CHECK (role_code IN ('Member', 'Viewer')),
    access_profile_id uuid NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (tenant_id, role_code),
    FOREIGN KEY (tenant_id, access_profile_id)
        REFERENCES access_profiles(tenant_id, access_profile_id)
);

CREATE TABLE saas_memberships (
    tenant_id text NOT NULL REFERENCES saas_subscriptions(tenant_id) ON DELETE CASCADE,
    user_id uuid NOT NULL,
    content_role text NULL CHECK (content_role IN ('Member', 'Viewer')),
    is_tenant_administrator boolean NOT NULL DEFAULT false,
    status text NOT NULL CHECK (status IN ('Active', 'Suspended', 'Removed')),
    invited_by_user_id uuid NULL,
    joined_at timestamptz NOT NULL,
    suspended_at timestamptz NULL,
    removed_at timestamptz NULL,
    version bigint NOT NULL DEFAULT 1 CHECK (version > 0),
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (tenant_id, user_id),
    FOREIGN KEY (tenant_id, user_id) REFERENCES users(tenant_id, user_id),
    FOREIGN KEY (tenant_id, invited_by_user_id) REFERENCES users(tenant_id, user_id),
    FOREIGN KEY (tenant_id, content_role) REFERENCES saas_access_roles(tenant_id, role_code),
    CHECK (content_role IS NOT NULL OR is_tenant_administrator),
    CHECK (suspended_at IS NULL OR status = 'Suspended'),
    CHECK (removed_at IS NULL OR status = 'Removed')
);

CREATE INDEX ix_saas_memberships_status
    ON saas_memberships(tenant_id, status, content_role);

CREATE TABLE saas_member_invitations (
    invitation_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES saas_subscriptions(tenant_id) ON DELETE CASCADE,
    email text NOT NULL,
    normalized_email text NOT NULL,
    display_name text NULL,
    content_role text NULL CHECK (content_role IN ('Member', 'Viewer')),
    is_tenant_administrator boolean NOT NULL DEFAULT false,
    status text NOT NULL CHECK (status IN ('Pending', 'Accepted', 'Revoked', 'Expired')),
    invited_by_user_id uuid NOT NULL,
    accepted_by_user_id uuid NULL,
    expires_at timestamptz NOT NULL,
    accepted_at timestamptz NULL,
    revoked_at timestamptz NULL,
    version bigint NOT NULL DEFAULT 1 CHECK (version > 0),
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, invited_by_user_id) REFERENCES users(tenant_id, user_id),
    FOREIGN KEY (tenant_id, accepted_by_user_id) REFERENCES users(tenant_id, user_id),
    FOREIGN KEY (tenant_id, content_role) REFERENCES saas_access_roles(tenant_id, role_code),
    CHECK (normalized_email = lower(trim(email))),
    CHECK (content_role IS NOT NULL OR is_tenant_administrator),
    CHECK (accepted_at IS NULL OR status = 'Accepted'),
    CHECK (revoked_at IS NULL OR status = 'Revoked')
);

CREATE UNIQUE INDEX uq_saas_member_invitations_pending_email
    ON saas_member_invitations(tenant_id, normalized_email)
    WHERE status = 'Pending';

CREATE INDEX ix_saas_member_invitations_status
    ON saas_member_invitations(tenant_id, status, expires_at);

CREATE FUNCTION protect_last_active_saas_administrator()
RETURNS trigger
LANGUAGE plpgsql
AS $$
BEGIN
    IF OLD.is_tenant_administrator
       AND OLD.status = 'Active'
       AND (NOT NEW.is_tenant_administrator OR NEW.status <> 'Active')
       AND NOT EXISTS (
           SELECT 1
           FROM saas_memberships
           WHERE tenant_id = OLD.tenant_id
             AND user_id <> OLD.user_id
             AND is_tenant_administrator
             AND status = 'Active')
    THEN
        RAISE EXCEPTION 'The final active SaaS tenant administrator cannot be demoted or suspended.'
            USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END
$$;

CREATE TRIGGER trg_protect_last_active_saas_administrator
BEFORE UPDATE ON saas_memberships
FOR EACH ROW
EXECUTE FUNCTION protect_last_active_saas_administrator();
