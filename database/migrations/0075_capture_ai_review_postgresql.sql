ALTER TABLE capture_ai_results
    ADD COLUMN candidate_ordinal integer NOT NULL DEFAULT 1 CHECK (candidate_ordinal > 0),
    ADD COLUMN review_status text NOT NULL DEFAULT 'Pending'
        CHECK (review_status IN ('Pending', 'Accepted', 'PartiallyAccepted', 'Rejected')),
    ADD COLUMN reviewed_by text NULL,
    ADD COLUMN review_json jsonb NULL,
    ADD COLUMN reviewed_at timestamptz NULL;

ALTER TABLE capture_ai_results
    ADD CONSTRAINT ck_capture_ai_results_review_state CHECK (
        (review_status = 'Pending' AND reviewed_by IS NULL AND reviewed_at IS NULL)
        OR (review_status <> 'Pending' AND reviewed_by IS NOT NULL AND reviewed_at IS NOT NULL)
    );

CREATE INDEX ix_capture_ai_results_pending_review
    ON capture_ai_results(tenant_id, session_id, candidate_ordinal, completed_at DESC)
    WHERE review_status = 'Pending';

COMMENT ON COLUMN capture_ai_results.review_json IS
    'Auditable reviewer decision containing accepted field keys or classification decision, never the model prompt.';
