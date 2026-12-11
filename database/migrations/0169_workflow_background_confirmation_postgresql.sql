ALTER TABLE workflow_runtime_operation_history
    DROP CONSTRAINT workflow_runtime_operation_history_operation_type_check,
    ADD CONSTRAINT workflow_runtime_operation_history_operation_type_check CHECK
      (operation_type IN ('Cancelled','Retried','Reassigned','SlaNotified','SlaReassigned','SlaEscalated',
       'SlaAutoApproved','SlaAutoRejected','SlaTerminated','CommentAdded','Terminated','RepeatBackgroundStopped','BackgroundResultConfirmed'));
CREATE UNIQUE INDEX ux_workflow_background_confirmation ON workflow_runtime_operation_history
    (tenant_id,workflow_instance_id,(new_value_json->>'jobKind'),(new_value_json->>'jobId'))
    WHERE operation_type='BackgroundResultConfirmed';

CREATE FUNCTION workflow_protect_background_confirmation() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF OLD.operation_type='BackgroundResultConfirmed' THEN
        RAISE EXCEPTION 'Confirmed background results are immutable' USING ERRCODE='55000';
    END IF;
    IF TG_OP='DELETE' THEN RETURN OLD; END IF;
    RETURN NEW;
END $$;
CREATE TRIGGER workflow_background_confirmation_immutable BEFORE UPDATE OR DELETE
ON workflow_runtime_operation_history FOR EACH ROW EXECUTE FUNCTION workflow_protect_background_confirmation();
