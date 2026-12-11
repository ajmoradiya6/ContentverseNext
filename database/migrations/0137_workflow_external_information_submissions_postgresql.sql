ALTER TABLE workflow_external_request_submissions
    ADD COLUMN IF NOT EXISTS submission_json jsonb NOT NULL DEFAULT '{}'::jsonb;

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint
        WHERE conname = 'ck_workflow_external_request_submission_json_bounded') THEN
        ALTER TABLE workflow_external_request_submissions
            ADD CONSTRAINT ck_workflow_external_request_submission_json_bounded
            CHECK (jsonb_typeof(submission_json) = 'object'
                AND octet_length(submission_json::text) <= 131072);
    END IF;
END $$;

COMMENT ON COLUMN workflow_external_request_submissions.submission_json IS
    'Validated bounded external information response. Public capabilities never expose internal target field keys.';
