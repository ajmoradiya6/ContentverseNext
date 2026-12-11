-- Commit-time fencing is required: a worker can lose its lease while rendering or
-- downloading a file. Checking the queue only after saving the file is too late.
CREATE FUNCTION workflow_guard_stopped_artifact() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE stopped text;
BEGIN
    SELECT last_error_code INTO stopped FROM workflow_generation_jobs
    WHERE tenant_id=NEW.tenant_id AND document_id=NEW.document_id
      AND workflow_generation_job_id=NEW.content_item_id FOR SHARE;
    IF stopped IN ('WorkflowRepeatStopped','WorkflowRepeatResultUnknown')
       AND (TG_TABLE_NAME='document_content_items' OR NOT EXISTS (
         SELECT 1 FROM document_content_item_versions WHERE tenant_id=NEW.tenant_id AND content_item_id=NEW.content_item_id)) THEN
        RAISE EXCEPTION 'Workflow operation stopped; late generated file cannot be committed' USING ERRCODE='55000';
    END IF;
    IF TG_TABLE_NAME='document_content_item_versions' THEN
        -- Match the actual provider envelope, not just an arbitrary actor prefix.
        FOR stopped IN SELECT error_code FROM external_signature_envelopes
          WHERE tenant_id=NEW.tenant_id AND document_id=NEW.document_id
            AND workflow_instance_id IS NOT NULL AND external_envelope_id IS NOT NULL
            AND NEW.created_by=(CASE provider_code WHEN 'docusign' THEN 'docusign:' WHEN 'adobe-sign' THEN 'adobe-sign:' ELSE 'unsupported:' END)||external_envelope_id
          ORDER BY envelope_request_id FOR SHARE
        LOOP
            IF stopped IN ('WorkflowRepeatStopped','WorkflowRepeatResultUnknown') THEN
                RAISE EXCEPTION 'Workflow operation stopped; late signed file cannot be committed' USING ERRCODE='55000';
            END IF;
        END LOOP;
    END IF;
    RETURN NEW;
END $$;

CREATE TRIGGER workflow_generation_commit_fence BEFORE INSERT ON document_content_items
FOR EACH ROW EXECUTE FUNCTION workflow_guard_stopped_artifact();
CREATE TRIGGER workflow_background_version_commit_fence BEFORE INSERT ON document_content_item_versions
FOR EACH ROW EXECUTE FUNCTION workflow_guard_stopped_artifact();

ALTER TABLE workflow_runtime_operation_history
    DROP CONSTRAINT IF EXISTS workflow_runtime_operation_history_operation_type_check,
    ADD CONSTRAINT workflow_runtime_operation_history_operation_type_check CHECK
      (operation_type IN ('Cancelled','Retried','Reassigned','SlaNotified','SlaReassigned','SlaEscalated',
       'SlaAutoApproved','SlaAutoRejected','SlaTerminated','CommentAdded','Terminated','RepeatBackgroundStopped'));
