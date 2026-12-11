INSERT INTO features (feature_code, display_name, description)
VALUES ('forms.external-intake', 'External intake forms', 'Design and operate secure customer-facing document intake forms.')
ON CONFLICT (feature_code) DO UPDATE SET
    display_name = EXCLUDED.display_name,
    description = EXCLUDED.description;

INSERT INTO permissions (permission_code, display_name, description, required_feature_code)
VALUES
    ('forms.view', 'View forms', 'View Forms catalogs and definitions.', 'forms.external-intake'),
    ('forms.manage', 'Manage forms', 'Create, edit, duplicate, and archive form drafts.', 'forms.external-intake'),
    ('forms.publish', 'Publish forms', 'Publish, pause, and resume external forms.', 'forms.external-intake'),
    ('forms.submissions.view', 'View form submissions', 'View governed external form submissions.', 'forms.external-intake'),
    ('forms.submissions.retry', 'Retry form submissions', 'Retry or resolve failed form finalization.', 'forms.external-intake')
ON CONFLICT (permission_code) DO UPDATE SET
    display_name = EXCLUDED.display_name,
    description = EXCLUDED.description,
    required_feature_code = EXCLUDED.required_feature_code,
    is_active = true,
    updated_at = now();

CREATE TABLE forms (
    form_id uuid PRIMARY KEY,
    tenant_id text NOT NULL REFERENCES tenants(tenant_id),
    form_code text NOT NULL CHECK (length(btrim(form_code)) BETWEEN 1 AND 80),
    name text NOT NULL CHECK (length(btrim(name)) BETWEEN 1 AND 160),
    description text NULL CHECK (description IS NULL OR length(description) <= 1000),
    status text NOT NULL DEFAULT 'DraftOnly'
        CHECK (status IN ('DraftOnly', 'Published', 'Paused', 'Archived')),
    current_draft_version_id uuid NULL,
    current_published_version_id uuid NULL,
    row_version bigint NOT NULL DEFAULT 1 CHECK (row_version > 0),
    created_by text NOT NULL,
    updated_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, form_id)
);

CREATE UNIQUE INDEX ux_forms_tenant_code_ci ON forms(tenant_id, lower(form_code));
CREATE INDEX ix_forms_tenant_status_updated ON forms(tenant_id, status, updated_at DESC);

CREATE TABLE form_versions (
    form_version_id uuid PRIMARY KEY,
    form_id uuid NOT NULL,
    tenant_id text NOT NULL,
    version_number integer NOT NULL CHECK (version_number > 0),
    lifecycle text NOT NULL CHECK (lifecycle IN ('Draft', 'Published', 'Superseded', 'Retired')),
    schema_version text NOT NULL CHECK (length(btrim(schema_version)) BETWEEN 1 AND 20),
    definition_json jsonb NOT NULL CHECK (jsonb_typeof(definition_json) = 'object'),
    definition_hash text NOT NULL CHECK (length(definition_hash) = 64),
    pdf_template_object_id uuid NULL,
    room_id uuid NULL,
    base_folder_id uuid NULL,
    document_type_id uuid NULL,
    document_type_row_version bigint NULL,
    workflow_id uuid NULL,
    workflow_version integer NULL,
    destination_pattern text NULL CHECK (destination_pattern IS NULL OR length(destination_pattern) <= 1000),
    mapping_json jsonb NOT NULL DEFAULT '{}'::jsonb CHECK (jsonb_typeof(mapping_json) = 'object'),
    access_policy_json jsonb NOT NULL DEFAULT '{}'::jsonb CHECK (jsonb_typeof(access_policy_json) = 'object'),
    published_by text NULL,
    published_at timestamptz NULL,
    created_by text NOT NULL,
    updated_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    row_version bigint NOT NULL DEFAULT 1 CHECK (row_version > 0),
    UNIQUE (form_id, version_number),
    UNIQUE (tenant_id, form_version_id),
    FOREIGN KEY (tenant_id, form_id) REFERENCES forms(tenant_id, form_id) ON DELETE CASCADE,
    FOREIGN KEY (room_id) REFERENCES rooms(room_id),
    FOREIGN KEY (base_folder_id) REFERENCES repository_folders(folder_id),
    FOREIGN KEY (document_type_id) REFERENCES document_types(document_type_id),
    FOREIGN KEY (workflow_id, workflow_version) REFERENCES workflow_versions(workflow_id, version_number)
);

CREATE UNIQUE INDEX ux_form_versions_one_draft
    ON form_versions(form_id) WHERE lifecycle = 'Draft';
CREATE UNIQUE INDEX ux_form_versions_one_published
    ON form_versions(form_id) WHERE lifecycle = 'Published';
CREATE INDEX ix_form_versions_tenant_form ON form_versions(tenant_id, form_id, version_number DESC);

ALTER TABLE forms
    ADD CONSTRAINT fk_forms_current_draft
        FOREIGN KEY (tenant_id, current_draft_version_id)
        REFERENCES form_versions(tenant_id, form_version_id),
    ADD CONSTRAINT fk_forms_current_published
        FOREIGN KEY (tenant_id, current_published_version_id)
        REFERENCES form_versions(tenant_id, form_version_id);

CREATE TABLE form_publications (
    publication_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    form_id uuid NOT NULL,
    current_form_version_id uuid NOT NULL,
    publication_key_hash text NOT NULL CHECK (length(publication_key_hash) = 64),
    slug text NULL,
    access_mode text NOT NULL DEFAULT 'Public'
        CHECK (access_mode IN ('Public', 'VerifiedEmail', 'InvitationOnly')),
    status text NOT NULL DEFAULT 'Active'
        CHECK (status IN ('Active', 'Paused', 'Expired', 'Revoked')),
    available_from timestamptz NULL,
    available_until timestamptz NULL,
    submission_limit bigint NULL CHECK (submission_limit IS NULL OR submission_limit > 0),
    brand_profile_id uuid NULL,
    custom_host_id uuid NULL,
    embed_origins_json jsonb NOT NULL DEFAULT '[]'::jsonb CHECK (jsonb_typeof(embed_origins_json) = 'array'),
    row_version bigint NOT NULL DEFAULT 1 CHECK (row_version > 0),
    created_by text NOT NULL,
    updated_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, publication_id),
    UNIQUE (tenant_id, form_id),
    UNIQUE (publication_key_hash),
    FOREIGN KEY (tenant_id, form_id) REFERENCES forms(tenant_id, form_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, current_form_version_id)
        REFERENCES form_versions(tenant_id, form_version_id)
);

CREATE UNIQUE INDEX ux_form_publications_tenant_slug_ci
    ON form_publications(tenant_id, lower(slug)) WHERE slug IS NOT NULL;
CREATE INDEX ix_form_publications_tenant_status
    ON form_publications(tenant_id, status, updated_at DESC);

CREATE OR REPLACE FUNCTION prevent_published_form_version_mutation()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'DELETE' AND OLD.lifecycle <> 'Draft' THEN
        RAISE EXCEPTION 'Published form versions are immutable';
    END IF;
    IF TG_OP = 'UPDATE' AND OLD.lifecycle <> 'Draft' AND (
        NEW.schema_version IS DISTINCT FROM OLD.schema_version OR
        NEW.definition_json IS DISTINCT FROM OLD.definition_json OR
        NEW.definition_hash IS DISTINCT FROM OLD.definition_hash OR
        NEW.pdf_template_object_id IS DISTINCT FROM OLD.pdf_template_object_id OR
        NEW.room_id IS DISTINCT FROM OLD.room_id OR
        NEW.base_folder_id IS DISTINCT FROM OLD.base_folder_id OR
        NEW.document_type_id IS DISTINCT FROM OLD.document_type_id OR
        NEW.document_type_row_version IS DISTINCT FROM OLD.document_type_row_version OR
        NEW.workflow_id IS DISTINCT FROM OLD.workflow_id OR
        NEW.workflow_version IS DISTINCT FROM OLD.workflow_version OR
        NEW.destination_pattern IS DISTINCT FROM OLD.destination_pattern OR
        NEW.mapping_json IS DISTINCT FROM OLD.mapping_json OR
        NEW.access_policy_json IS DISTINCT FROM OLD.access_policy_json
    ) THEN
        RAISE EXCEPTION 'Published form version content is immutable';
    END IF;
    IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
    RETURN NEW;
END;
$$;

CREATE TRIGGER trg_form_versions_immutable
BEFORE UPDATE OR DELETE ON form_versions
FOR EACH ROW EXECUTE FUNCTION prevent_published_form_version_mutation();
