CREATE TABLE form_invitations (
    invitation_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    publication_id uuid NOT NULL,
    form_version_id uuid NOT NULL,
    capability_hash text NOT NULL CHECK (length(capability_hash) = 64),
    recipient_email text NOT NULL CHECK (length(btrim(recipient_email)) BETWEEN 3 AND 320),
    prefill_json jsonb NOT NULL DEFAULT '{}'::jsonb CHECK (jsonb_typeof(prefill_json) = 'object'),
    single_use boolean NOT NULL DEFAULT true,
    expires_at timestamptz NOT NULL,
    use_count integer NOT NULL DEFAULT 0 CHECK (use_count >= 0),
    consumed_at timestamptz NULL,
    revoked_at timestamptz NULL,
    created_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, invitation_id),
    UNIQUE (capability_hash),
    FOREIGN KEY (tenant_id, publication_id) REFERENCES form_publications(tenant_id, publication_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, form_version_id) REFERENCES form_versions(tenant_id, form_version_id)
);

CREATE INDEX ix_form_invitations_tenant_publication
    ON form_invitations(tenant_id, publication_id, created_at DESC);
CREATE INDEX ix_form_invitations_active
    ON form_invitations(expires_at) WHERE revoked_at IS NULL;

CREATE TABLE form_invitation_access_capabilities (
    capability_hash text PRIMARY KEY CHECK (length(capability_hash) = 64),
    tenant_id text NOT NULL,
    publication_id uuid NOT NULL,
    invitation_id uuid NOT NULL,
    expires_at timestamptz NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, publication_id) REFERENCES form_publications(tenant_id, publication_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, invitation_id) REFERENCES form_invitations(tenant_id, invitation_id) ON DELETE CASCADE
);

CREATE INDEX ix_form_invitation_access_expiry
    ON form_invitation_access_capabilities(expires_at);
