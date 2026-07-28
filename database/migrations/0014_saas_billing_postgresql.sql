CREATE TABLE billing_provider_prices (
    provider text NOT NULL,
    plan_code text NOT NULL REFERENCES product_plans(plan_code),
    external_product_id text NOT NULL,
    external_price_id text NOT NULL,
    currency text NOT NULL CHECK (length(currency) = 3),
    unit_amount_minor bigint NOT NULL CHECK (unit_amount_minor >= 0),
    billing_interval text NOT NULL CHECK (billing_interval IN ('month', 'year')),
    is_active boolean NOT NULL DEFAULT true,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (provider, plan_code),
    UNIQUE (provider, external_price_id)
);

CREATE TABLE billing_checkout_sessions (
    checkout_session_id text PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES saas_subscriptions(tenant_id) ON DELETE CASCADE,
    provider text NOT NULL,
    plan_code text NOT NULL REFERENCES product_plans(plan_code),
    requested_seats integer NOT NULL CHECK (requested_seats > 0),
    initiated_by_user_id uuid NOT NULL,
    status text NOT NULL CHECK (status IN ('Open', 'Completed', 'Expired')),
    expires_at timestamptz NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, initiated_by_user_id)
        REFERENCES users(tenant_id, user_id)
);

CREATE INDEX ix_billing_checkout_sessions_tenant
    ON billing_checkout_sessions(tenant_id, created_at DESC);

CREATE TABLE billing_provider_events (
    provider text NOT NULL,
    event_id text NOT NULL,
    event_type text NOT NULL,
    tenant_id text NULL REFERENCES tenants(tenant_id),
    payload_sha256 text NOT NULL,
    occurred_at timestamptz NOT NULL,
    processed_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (provider, event_id)
);

ALTER TABLE saas_subscriptions
    ADD COLUMN billing_provider text NULL,
    ADD COLUMN external_customer_id text NULL,
    ADD COLUMN external_price_id text NULL,
    ADD COLUMN cancel_at_period_end boolean NOT NULL DEFAULT false,
    ADD COLUMN billing_provider_updated_at timestamptz NULL;

CREATE UNIQUE INDEX uq_saas_subscriptions_provider_subscription
    ON saas_subscriptions(billing_provider, external_subscription_id)
    WHERE external_subscription_id IS NOT NULL;
