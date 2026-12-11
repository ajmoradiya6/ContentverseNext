CREATE TABLE saved_advanced_searches (
    saved_search_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    user_id text NOT NULL,
    name text NOT NULL CHECK (length(btrim(name)) BETWEEN 1 AND 120),
    criteria_json jsonb NOT NULL,
    row_version bigint NOT NULL DEFAULT 1 CHECK (row_version > 0),
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, user_id, name),
    UNIQUE (tenant_id, saved_search_id)
);

CREATE INDEX ix_saved_advanced_searches_user
    ON saved_advanced_searches(tenant_id, user_id, updated_at DESC);

CREATE INDEX ix_document_metadata_search_text
    ON document_metadata_values (
        tenant_id, document_type_id, field_key, lower(value_json #>> '{}'))
    WHERE is_searchable = true
      AND is_sensitive = false
      AND field_type IN ('Text', 'MultilineText', 'Email', 'User', 'Select');

CREATE INDEX ix_document_metadata_search_scalar
    ON document_metadata_values (
        tenant_id, document_type_id, field_key, (value_json #>> '{}'))
    WHERE is_searchable = true
      AND is_sensitive = false
      AND field_type IN ('Number', 'Currency', 'AutoSequence', 'Date', 'DateTime', 'Checkbox');

CREATE INDEX ix_document_metadata_search_array
    ON document_metadata_values USING gin (value_json)
    WHERE is_searchable = true
      AND is_sensitive = false
      AND field_type = 'MultiSelect';
