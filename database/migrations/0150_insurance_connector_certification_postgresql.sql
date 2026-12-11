CREATE TABLE insurance_connector_adapters (
    adapter_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id) ON DELETE CASCADE,
    connection_id uuid NOT NULL,
    adapter_code text NOT NULL,
    adapter_version text NOT NULL,
    contract_version text NOT NULL DEFAULT '1.0',
    customer_system_profile text NOT NULL,
    status text NOT NULL DEFAULT 'Draft'
        CHECK (status IN ('Draft', 'Certified', 'Active', 'Suspended', 'Revoked', 'Expired')),
    supported_operations_json jsonb NOT NULL DEFAULT '[]'::jsonb
        CHECK (jsonb_typeof(supported_operations_json) = 'array'),
    certified_operations_json jsonb NOT NULL DEFAULT '[]'::jsonb
        CHECK (jsonb_typeof(certified_operations_json) = 'array'),
    conformance_suite_version text NULL,
    evidence_sha256 text NULL,
    certified_by text NULL,
    certified_at timestamptz NULL,
    certification_expires_at timestamptz NULL,
    financial_actions_enabled boolean NOT NULL DEFAULT false,
    business_approval_reference text NULL,
    activated_by text NULL,
    activated_at timestamptz NULL,
    row_version bigint NOT NULL DEFAULT 1,
    created_by text NOT NULL,
    updated_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, connection_id)
        REFERENCES integration_connections(tenant_id, connection_id) ON DELETE CASCADE,
    CHECK (contract_version = '1.0'),
    CHECK (evidence_sha256 IS NULL OR evidence_sha256 ~ '^[0-9A-Fa-f]{64}$'),
    CHECK (NOT financial_actions_enabled OR
        (status = 'Active' AND business_approval_reference IS NOT NULL)),
    UNIQUE (tenant_id, adapter_id)
);

CREATE UNIQUE INDEX ux_insurance_connector_adapter_identity
    ON insurance_connector_adapters(
        tenant_id, lower(adapter_code), adapter_version, lower(customer_system_profile));

CREATE INDEX ix_insurance_connector_adapter_connection
    ON insurance_connector_adapters(tenant_id, connection_id, status);

CREATE TABLE insurance_connector_certification_events (
    event_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id) ON DELETE CASCADE,
    adapter_id uuid NOT NULL,
    event_type text NOT NULL
        CHECK (event_type IN ('DraftSaved', 'Certified', 'Activated', 'Suspended', 'Revoked')),
    adapter_version text NOT NULL,
    contract_version text NOT NULL,
    conformance_suite_version text NULL,
    operation_codes_json jsonb NOT NULL DEFAULT '[]'::jsonb
        CHECK (jsonb_typeof(operation_codes_json) = 'array'),
    evidence_sha256 text NULL,
    financial_actions_enabled boolean NOT NULL DEFAULT false,
    business_approval_reference text NULL,
    reason text NULL,
    actor_user_id text NOT NULL,
    occurred_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, adapter_id)
        REFERENCES insurance_connector_adapters(tenant_id, adapter_id) ON DELETE CASCADE
);

CREATE INDEX ix_insurance_connector_certification_events
    ON insurance_connector_certification_events(tenant_id, adapter_id, occurred_at DESC);

COMMENT ON TABLE insurance_connector_adapters IS
    'Tenant-specific insurance claim-system adapters certified against the versioned Contentverse canonical contract. Financial execution requires separate business approval.';

COMMENT ON TABLE insurance_connector_certification_events IS
    'Append-only technical certification and activation evidence for insurance adapters.';
