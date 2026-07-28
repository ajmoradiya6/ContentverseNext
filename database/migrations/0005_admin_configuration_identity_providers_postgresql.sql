ALTER TABLE external_user_identities
    ADD COLUMN tenant_id text NULL;

UPDATE external_user_identities identity
SET tenant_id = users.tenant_id
FROM users
WHERE users.user_id = identity.user_id;

ALTER TABLE external_user_identities
    ALTER COLUMN tenant_id SET NOT NULL;

ALTER TABLE external_user_identities
    DROP CONSTRAINT external_user_identities_provider_id_fkey,
    DROP CONSTRAINT external_user_identities_provider_id_provider_subject_key;

ALTER TABLE external_identity_providers
    DROP CONSTRAINT external_identity_providers_pkey,
    ADD PRIMARY KEY (tenant_id, provider_id),
    ADD COLUMN client_secret_reference text NULL REFERENCES secret_references(secret_reference),
    ADD COLUMN version bigint NOT NULL DEFAULT 1 CHECK (version > 0),
    ADD COLUMN updated_by text NOT NULL DEFAULT 'migration';

ALTER TABLE external_user_identities
    ADD CONSTRAINT fk_external_user_identity_provider
        FOREIGN KEY (tenant_id, provider_id)
        REFERENCES external_identity_providers(tenant_id, provider_id),
    ADD CONSTRAINT uq_external_user_identity_subject
        UNIQUE (tenant_id, provider_id, provider_subject);

CREATE INDEX ix_external_identity_providers_tenant
    ON external_identity_providers(tenant_id, display_name);

CREATE TABLE external_identity_provider_history (
    external_identity_provider_history_id uuid PRIMARY KEY,
    tenant_id text NOT NULL,
    provider_id text NOT NULL,
    provider_type text NOT NULL,
    display_name text NOT NULL,
    authority_url text NULL,
    client_id text NULL,
    client_secret_reference text NULL,
    metadata_json jsonb NOT NULL,
    is_enabled boolean NOT NULL,
    version bigint NOT NULL CHECK (version > 0),
    changed_by text NOT NULL,
    changed_at timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX ix_external_identity_provider_history_lookup
    ON external_identity_provider_history(tenant_id, provider_id, changed_at DESC);

INSERT INTO configuration_definitions (
    setting_key, section, display_name, description, value_type,
    allow_deployment_override, allow_tenant_override, allow_room_override,
    is_secret, default_value_json, validation_json
) VALUES
    ('documents.download-format', 'Documents', 'Download format', 'Default permitted document download format.', 'String', true, true, true, false, '"Original"'::jsonb, '{"enum":["Original","PDF","TIFF"]}'::jsonb),
    ('documents.convert-to-pdf-mode', 'Documents', 'Convert to PDF mode', 'Default conversion behavior for supported source documents.', 'String', true, true, true, false, '"Automatic"'::jsonb, '{"maxLength":50}'::jsonb),
    ('documents.drag-drop-enabled', 'Documents', 'Drag and drop enabled', 'Allows drag and drop operations on nodes and records.', 'Boolean', true, true, true, false, 'true'::jsonb, '{}'::jsonb),
    ('documents.export-use-document-name', 'Documents', 'Use document name during export', 'Uses the document name for exported and emailed files.', 'Boolean', true, true, true, false, 'true'::jsonb, '{}'::jsonb),
    ('documents.navigation-sort', 'Documents', 'Navigation sort', 'Default navigation-tree ordering.', 'String', true, true, true, false, '"ProductDefault"'::jsonb, '{"maxLength":50}'::jsonb),
    ('ocr.default-language', 'OCR', 'Default OCR language', 'Default OCR language code.', 'String', true, true, true, false, '"eng"'::jsonb, '{"maxLength":35}'::jsonb),
    ('ocr.code-page', 'OCR', 'OCR code page', 'Default OCR code-page identifier.', 'String', true, true, true, false, '"UTF-8"'::jsonb, '{"maxLength":50}'::jsonb),
    ('pdf.retain-color', 'PDF', 'Retain color', 'Retains source colors during PDF conversion.', 'Boolean', true, true, true, false, 'true'::jsonb, '{}'::jsonb),
    ('pdf.retain-orientation', 'PDF', 'Retain orientation', 'Retains source page orientation during PDF conversion.', 'Boolean', true, true, true, false, 'true'::jsonb, '{}'::jsonb),
    ('pdf.quality', 'PDF', 'PDF quality', 'PDF conversion quality percentage.', 'Integer', true, true, true, false, '85'::jsonb, '{"minimum":1,"maximum":100}'::jsonb),
    ('pdf.color-depth', 'PDF', 'PDF color depth', 'PDF conversion color depth.', 'Integer', true, true, true, false, '24'::jsonb, '{"enum":[1,8,24,32]}'::jsonb),
    ('pdf.jpeg-quality-factor', 'PDF', 'JPEG quality factor', 'JPEG quality used for PDF images.', 'Integer', true, true, true, false, '85'::jsonb, '{"minimum":1,"maximum":100}'::jsonb),
    ('pdf.cache.maximum-documents', 'PDF', 'Maximum cached documents', 'Maximum converted documents retained in the PDF cache.', 'Integer', true, true, false, false, '100'::jsonb, '{"minimum":0,"maximum":100000}'::jsonb),
    ('viewer.pdf-mode', 'Viewer', 'PDF viewer mode', 'Provider-neutral PDF viewer routing mode.', 'String', true, true, true, false, '"Automatic"'::jsonb, '{"enum":["Automatic","Lightweight","BroadFormat"]}'::jsonb),
    ('viewer.office-mode', 'Viewer', 'Office viewer mode', 'Provider-neutral Office viewer routing mode.', 'String', true, true, true, false, '"Automatic"'::jsonb, '{"enum":["Automatic","Lightweight","BroadFormat"]}'::jsonb),
    ('viewer.office.editing-enabled', 'Viewer', 'Office editing enabled', 'Allows supported browser-based Office editing.', 'Boolean', true, true, true, false, 'false'::jsonb, '{}'::jsonb),
    ('security.captcha-enabled', 'Security', 'CAPTCHA enabled', 'Requires CAPTCHA on configured authentication flows.', 'Boolean', true, true, false, false, 'false'::jsonb, '{}'::jsonb),
    ('security.sensitive-action-reauthentication', 'Security', 'Sensitive action reauthentication', 'Requires reauthentication for sensitive actions.', 'Boolean', true, true, false, false, 'true'::jsonb, '{}'::jsonb),
    ('security.session-timeout-minutes', 'Security', 'Session timeout', 'Idle session timeout in minutes.', 'Integer', true, true, false, false, '30'::jsonb, '{"minimum":5,"maximum":1440}'::jsonb),
    ('signature.timestamp-enabled', 'DigitalSignature', 'Signature timestamp enabled', 'Adds a trusted timestamp when supported.', 'Boolean', true, true, true, false, 'true'::jsonb, '{}'::jsonb),
    ('signature.burn-on-save', 'DigitalSignature', 'Burn signature on save', 'Burns the visual signature into saved renditions.', 'Boolean', true, true, true, false, 'false'::jsonb, '{}'::jsonb),
    ('signature.display-date-only', 'DigitalSignature', 'Display signature date only', 'Displays only date/time in supported signature appearances.', 'Boolean', true, true, true, false, 'false'::jsonb, '{}'::jsonb),
    ('redaction.display-mode', 'Redaction', 'Redaction display mode', 'Default visual mode for applied redactions.', 'String', true, true, true, false, '"Blackout"'::jsonb, '{"enum":["Blackout","Whiteout"]}'::jsonb),
    ('integrations.wopi.base-url', 'Integrations', 'WOPI base URL', 'Base URL for the configured WOPI integration.', 'String', true, true, false, false, '""'::jsonb, '{"maxLength":2048,"format":"uri-or-empty"}'::jsonb),
    ('services.pdf.base-url', 'Services', 'PDF service URL', 'Internal PDF worker service endpoint.', 'String', true, false, false, false, NULL, '{"maxLength":2048,"format":"uri"}'::jsonb),
    ('services.office.word-base-url', 'Services', 'Word service URL', 'Internal Word worker service endpoint.', 'String', true, false, false, false, NULL, '{"maxLength":2048,"format":"uri"}'::jsonb),
    ('services.office.excel-base-url', 'Services', 'Excel service URL', 'Internal Excel worker service endpoint.', 'String', true, false, false, false, NULL, '{"maxLength":2048,"format":"uri"}'::jsonb),
    ('services.pdf-utility.base-url', 'Services', 'PDF utility service URL', 'Internal PDF utility service endpoint.', 'String', true, false, false, false, NULL, '{"maxLength":2048,"format":"uri"}'::jsonb),
    ('storage.s3.bucket', 'Storage', 'S3 bucket', 'S3-compatible object-storage bucket.', 'String', true, false, false, false, NULL, '{"maxLength":255}'::jsonb),
    ('storage.s3.region', 'Storage', 'S3 region', 'S3-compatible object-storage region.', 'String', true, false, false, false, NULL, '{"maxLength":100}'::jsonb),
    ('storage.s3.credentials', 'Storage', 'S3 credentials', 'Secret reference containing S3-compatible credentials.', 'String', true, false, false, true, NULL, '{}'::jsonb),
    ('notifications.pdf.failure-recipient', 'Notifications', 'PDF failure recipient', 'Recipient for PDF conversion failure notifications.', 'String', true, true, false, false, '""'::jsonb, '{"maxLength":320,"format":"email-or-empty"}'::jsonb),
    ('search.quick-find-page-size', 'Search', 'Quick-find page size', 'Number of records loaded by quick find.', 'Integer', true, true, true, false, '25'::jsonb, '{"minimum":10,"maximum":200}'::jsonb)
ON CONFLICT (setting_key) DO UPDATE SET
    section = EXCLUDED.section,
    display_name = EXCLUDED.display_name,
    description = EXCLUDED.description,
    value_type = EXCLUDED.value_type,
    allow_deployment_override = EXCLUDED.allow_deployment_override,
    allow_tenant_override = EXCLUDED.allow_tenant_override,
    allow_room_override = EXCLUDED.allow_room_override,
    is_secret = EXCLUDED.is_secret,
    validation_json = EXCLUDED.validation_json;
