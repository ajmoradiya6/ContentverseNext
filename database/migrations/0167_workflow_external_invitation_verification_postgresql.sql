-- Only new engine-created invitation snapshots opt in. Existing requests are unchanged.
ALTER TABLE workflow_external_requests ADD COLUMN recipient_verified_at timestamptz NULL;

CREATE FUNCTION workflow_external_invitation_matches(request workflow_external_requests)
RETURNS boolean LANGUAGE sql STABLE AS $$
    SELECT CASE WHEN request.request_payload_json->>'setupVersion' IS DISTINCT FROM '1'
        OR request.request_payload_json->'invitation' IS NULL THEN true
    ELSE COALESCE(request.request_payload_json->'invitation'->>'version'='1'
      AND request.expires_at>now() AND COALESCE(request.due_at,request.expires_at)>now()
      AND request.state IN ('Pending','Queued','Delivered','Viewed','PartiallyCompleted')
      AND EXISTS(SELECT 1 FROM workflow_instances i
          WHERE i.tenant_id=request.tenant_id AND i.workflow_instance_id=request.workflow_instance_id
            AND i.document_id=request.document_id AND i.status='Running' AND i.current_node_id=request.node_id
            AND i.current_iteration::text=request.request_payload_json->>'iteration')
      AND EXISTS(SELECT 1 FROM workflow_participant_contact_points c
        JOIN workflow_document_participants p ON p.tenant_id=c.tenant_id AND p.participant_id=c.participant_id
        JOIN documents d ON d.tenant_id=p.tenant_id AND d.document_id=p.document_id
        WHERE c.tenant_id=request.tenant_id AND c.participant_id=request.participant_id
          AND c.contact_point_id::text=request.request_payload_json->'invitation'->>'contactPointId'
          AND c.value_hash=request.request_payload_json->'invitation'->>'valueHash'
          AND c.is_active AND c.is_primary AND c.channel='Email' AND p.is_active
          AND p.preferred_channel='Email' AND p.consent_status NOT IN ('Denied','Withdrawn')
          AND p.document_id=request.document_id AND (p.workflow_instance_id IS NULL OR p.workflow_instance_id=request.workflow_instance_id)
          AND (request.request_payload_json->'invitation'->'recipientField' IS NULL
            OR request.request_payload_json->'invitation'->'recipientField'='null'::jsonb
            OR (d.document_type_id::text=request.request_payload_json->'invitation'->'recipientField'->>'documentTypeId'
              AND EXISTS(SELECT 1 FROM document_type_fields f JOIN document_metadata_values m
                ON m.tenant_id=d.tenant_id AND m.document_id=d.document_id AND m.field_id=f.field_id
                WHERE f.document_type_id=d.document_type_id AND NOT f.is_retired AND f.field_type='Email'
                  AND f.field_id::text=request.request_payload_json->'invitation'->'recipientField'->>'fieldId'
                  AND lower(btrim(m.value_json #>> '{}'))=lower(c.normalized_value)))))
      ,false) END
$$;

CREATE FUNCTION workflow_external_invitation_access(request workflow_external_requests)
RETURNS boolean LANGUAGE sql STABLE AS $$
    SELECT CASE WHEN request.request_payload_json->>'setupVersion' IS DISTINCT FROM '1'
        OR request.request_payload_json->'invitation' IS NULL THEN true
    ELSE request.recipient_verified_at IS NOT NULL AND workflow_external_invitation_matches(request) END
$$;
