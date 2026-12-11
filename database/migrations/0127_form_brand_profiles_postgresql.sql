CREATE TABLE form_brand_profiles (
    brand_profile_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    profile_name text NOT NULL DEFAULT 'Default customer brand' CHECK (length(trim(profile_name)) BETWEEN 1 AND 120),
    organization_name text NOT NULL CHECK (length(trim(organization_name)) BETWEEN 1 AND 160),
    primary_color text NOT NULL CHECK (primary_color ~ '^#[0-9A-Fa-f]{6}$'),
    primary_foreground text NOT NULL CHECK (primary_foreground IN ('#ffffff', '#111827')),
    support_text text NULL CHECK (support_text IS NULL OR length(support_text) <= 240),
    support_url text NULL CHECK (support_url IS NULL OR length(support_url) <= 1000),
    logo_object_id uuid NULL,
    logo_file_name text NULL,
    logo_media_type text NULL CHECK (logo_media_type IS NULL OR logo_media_type IN ('image/png', 'image/jpeg')),
    row_version bigint NOT NULL DEFAULT 1 CHECK (row_version > 0),
    created_by text NOT NULL,
    updated_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id),
    UNIQUE (tenant_id, brand_profile_id),
    FOREIGN KEY (tenant_id, logo_object_id) REFERENCES storage_objects(tenant_id, object_id)
);

ALTER TABLE form_publications
    ADD CONSTRAINT fk_form_publications_brand_profile
    FOREIGN KEY (tenant_id, brand_profile_id)
    REFERENCES form_brand_profiles(tenant_id, brand_profile_id);

CREATE INDEX ix_form_brand_profiles_logo ON form_brand_profiles(tenant_id, logo_object_id)
    WHERE logo_object_id IS NOT NULL;
