ALTER TABLE workflow_instances
    ADD COLUMN final_outcome text NULL
        CHECK (final_outcome IN ('Completed', 'Approved', 'Rejected', 'ChangesRequested'));

ALTER TABLE workflow_work_items
    ADD COLUMN signature_required_outcomes text[] NOT NULL DEFAULT ARRAY['Approved']::text[],
    ADD COLUMN rejection_reason_requirement text NOT NULL DEFAULT 'Optional'
        CHECK (rejection_reason_requirement IN ('Optional', 'Required'));

ALTER TABLE workflow_task_signature_evidence
    ADD COLUMN signed_outcome text NULL;

UPDATE workflow_task_signature_evidence evidence
SET signed_outcome = CASE item.node_type
    WHEN 'Approval' THEN 'Approved'
    ELSE 'Completed'
END
FROM workflow_work_items item
WHERE item.work_item_id = evidence.work_item_id;

ALTER TABLE workflow_task_signature_evidence
    ALTER COLUMN signed_outcome SET NOT NULL,
    ADD CONSTRAINT ck_workflow_signature_evidence_outcome
        CHECK (signed_outcome IN ('Completed', 'Approved', 'Rejected'));

UPDATE workflow_work_items
SET signature_required_outcomes = ARRAY['Completed']::text[]
WHERE node_type = 'HumanTask' AND signature_requirement = 'Required';

UPDATE workflow_instances instance
SET final_outcome = COALESCE(
    (
        SELECT CASE lower(history.outcome)
            WHEN 'approved' THEN 'Approved'
            WHEN 'rejected' THEN 'Rejected'
            WHEN 'changesrequested' THEN 'ChangesRequested'
            ELSE NULL
        END
        FROM workflow_transition_history history
        WHERE history.tenant_id = instance.tenant_id
          AND history.workflow_instance_id = instance.workflow_instance_id
          AND lower(history.outcome) IN ('approved', 'rejected', 'changesrequested')
        ORDER BY history.sequence_number DESC
        LIMIT 1
    ),
    'Completed')
WHERE instance.status = 'Completed' AND instance.final_outcome IS NULL;
