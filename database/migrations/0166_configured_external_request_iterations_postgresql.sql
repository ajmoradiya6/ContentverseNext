-- Existing requests retain the original uniqueness rule. Opt-in combined requests
-- use their engine-owned iteration snapshot, not legacy correction rounds (0..10).
ALTER TABLE workflow_external_requests
    DROP CONSTRAINT workflow_external_requests_workflow_instance_id_node_id_cor_key;

CREATE UNIQUE INDEX ux_workflow_external_request_legacy_round
    ON workflow_external_requests(workflow_instance_id, node_id, correction_round)
    WHERE request_payload_json->>'setupVersion' IS DISTINCT FROM '1';

CREATE UNIQUE INDEX ux_workflow_external_request_configured_iteration
    ON workflow_external_requests(workflow_instance_id, node_id, (request_payload_json->>'iteration'))
    WHERE request_payload_json->>'setupVersion' = '1';

ALTER TABLE workflow_external_requests ADD CONSTRAINT ck_workflow_external_request_configured_iteration
    CHECK (request_payload_json->>'setupVersion' IS DISTINCT FROM '1'
        OR (request_kind = 'Information'
            AND jsonb_typeof(request_payload_json->'iteration') = 'number'
            AND COALESCE(request_payload_json->>'iteration', '') ~ '^[1-9][0-9]{0,9}$'));
