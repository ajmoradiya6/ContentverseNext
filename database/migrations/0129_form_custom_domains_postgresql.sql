CREATE TABLE form_custom_hosts (
    custom_host_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    hostname text NOT NULL CHECK (length(hostname) BETWEEN 3 AND 253),
    contentverse_origin text NOT NULL CHECK (length(contentverse_origin) BETWEEN 8 AND 1000),
    status text NOT NULL CHECK (status IN ('PendingDns','CertificatePending','Active','Degraded','Disabled')),
    verification_name text NOT NULL,
    verification_value text NOT NULL,
    dns_verified_at timestamptz NULL,
    certificate_status text NOT NULL DEFAULT 'Pending'
        CHECK (certificate_status IN ('Pending','Ready','Expiring','Failed')),
    certificate_expires_at timestamptz NULL,
    last_health_checked_at timestamptz NULL,
    last_health_error_code text NULL,
    consecutive_health_failures integer NOT NULL DEFAULT 0 CHECK (consecutive_health_failures >= 0),
    row_version bigint NOT NULL DEFAULT 1 CHECK (row_version > 0),
    created_by text NOT NULL,
    updated_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, custom_host_id)
);

CREATE UNIQUE INDEX ux_form_custom_hosts_hostname_ci ON form_custom_hosts(lower(hostname));
CREATE INDEX ix_form_custom_hosts_health ON form_custom_hosts(status,last_health_checked_at)
    WHERE status IN ('CertificatePending','Active','Degraded');

ALTER TABLE form_publications
    ADD CONSTRAINT fk_form_publications_custom_host
    FOREIGN KEY (tenant_id, custom_host_id)
    REFERENCES form_custom_hosts(tenant_id, custom_host_id);
