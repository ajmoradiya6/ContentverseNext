CREATE TABLE form_pdf_templates (
    form_version_id uuid PRIMARY KEY,
    form_id uuid NOT NULL,
    tenant_id text NOT NULL,
    object_id uuid NOT NULL,
    original_file_name text NOT NULL CHECK (length(btrim(original_file_name)) BETWEEN 1 AND 255),
    media_type text NOT NULL CHECK (media_type = 'application/pdf'),
    page_count integer NOT NULL CHECK (page_count BETWEEN 1 AND 500),
    source_fields_json jsonb NOT NULL DEFAULT '[]'::jsonb
        CHECK (jsonb_typeof(source_fields_json) = 'array'),
    row_version bigint NOT NULL DEFAULT 1 CHECK (row_version > 0),
    created_by text NOT NULL,
    updated_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    FOREIGN KEY (tenant_id, form_id) REFERENCES forms(tenant_id, form_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, form_version_id)
        REFERENCES form_versions(tenant_id, form_version_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, object_id) REFERENCES storage_objects(tenant_id, object_id),
    UNIQUE (tenant_id, form_version_id),
    UNIQUE (tenant_id, object_id)
);

CREATE INDEX ix_form_pdf_templates_tenant_form
    ON form_pdf_templates(tenant_id, form_id);

ALTER TABLE form_versions
    ADD CONSTRAINT fk_form_versions_pdf_template_object
    FOREIGN KEY (tenant_id, pdf_template_object_id)
    REFERENCES storage_objects(tenant_id, object_id);

CREATE OR REPLACE FUNCTION prevent_published_form_pdf_template_mutation()
RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE version_lifecycle text;
BEGIN
    SELECT lifecycle INTO version_lifecycle
    FROM form_versions
    WHERE tenant_id = COALESCE(NEW.tenant_id, OLD.tenant_id)
      AND form_version_id = COALESCE(NEW.form_version_id, OLD.form_version_id);
    IF version_lifecycle <> 'Draft' THEN
        RAISE EXCEPTION 'Published form PDF templates are immutable';
    END IF;
    IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
    RETURN NEW;
END;
$$;

CREATE TRIGGER trg_form_pdf_templates_immutable
BEFORE UPDATE OR DELETE ON form_pdf_templates
FOR EACH ROW EXECUTE FUNCTION prevent_published_form_pdf_template_mutation();
