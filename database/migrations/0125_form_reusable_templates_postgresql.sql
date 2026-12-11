ALTER TABLE form_pdf_templates
    DROP CONSTRAINT IF EXISTS form_pdf_templates_tenant_id_object_id_key;

CREATE TABLE form_templates (
    template_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    template_code text NOT NULL CHECK (length(btrim(template_code)) BETWEEN 1 AND 80),
    name text NOT NULL CHECK (length(btrim(name)) BETWEEN 1 AND 160),
    description text NULL CHECK (description IS NULL OR length(description) <= 1000),
    source_form_id uuid NOT NULL,
    source_form_version_id uuid NOT NULL,
    schema_version text NOT NULL CHECK (length(btrim(schema_version)) BETWEEN 1 AND 20),
    definition_json jsonb NOT NULL CHECK (jsonb_typeof(definition_json) = 'object'),
    definition_hash text NOT NULL CHECK (length(definition_hash) = 64),
    mapping_json jsonb NOT NULL CHECK (jsonb_typeof(mapping_json) = 'object'),
    access_policy_json jsonb NOT NULL CHECK (jsonb_typeof(access_policy_json) = 'object'),
    room_id uuid NULL,
    base_folder_id uuid NULL,
    document_type_id uuid NULL,
    document_type_row_version bigint NULL,
    workflow_id uuid NULL,
    workflow_version integer NULL,
    destination_pattern text NULL CHECK (destination_pattern IS NULL OR length(destination_pattern) <= 1000),
    pdf_template_object_id uuid NULL,
    pdf_original_file_name text NULL,
    pdf_media_type text NULL,
    pdf_page_count integer NULL,
    pdf_source_fields_json jsonb NULL,
    created_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, template_id),
    UNIQUE (tenant_id, template_code),
    FOREIGN KEY (tenant_id, source_form_id) REFERENCES forms(tenant_id, form_id),
    FOREIGN KEY (tenant_id, source_form_version_id) REFERENCES form_versions(tenant_id, form_version_id),
    FOREIGN KEY (tenant_id, pdf_template_object_id) REFERENCES storage_objects(tenant_id, object_id),
    CHECK ((pdf_template_object_id IS NULL AND pdf_original_file_name IS NULL AND pdf_media_type IS NULL
            AND pdf_page_count IS NULL AND pdf_source_fields_json IS NULL)
        OR (pdf_template_object_id IS NOT NULL AND pdf_original_file_name IS NOT NULL
            AND pdf_media_type = 'application/pdf' AND pdf_page_count BETWEEN 1 AND 500
            AND jsonb_typeof(pdf_source_fields_json) = 'array'))
);

CREATE UNIQUE INDEX ux_form_templates_tenant_code_ci
    ON form_templates(tenant_id, lower(template_code));
CREATE INDEX ix_form_templates_tenant_created
    ON form_templates(tenant_id, created_at DESC);

CREATE OR REPLACE FUNCTION prevent_form_template_mutation()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'Reusable form template snapshots are immutable';
END;
$$;

CREATE TRIGGER trg_form_templates_immutable
BEFORE UPDATE OR DELETE ON form_templates
FOR EACH ROW EXECUTE FUNCTION prevent_form_template_mutation();
