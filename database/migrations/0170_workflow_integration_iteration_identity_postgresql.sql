-- Zero preserves the original one-job-per-step identity for all existing definitions.
ALTER TABLE workflow_integration_jobs ADD COLUMN iteration_number integer NOT NULL DEFAULT 0 CHECK (iteration_number >= 0);
DO $$
DECLARE old_constraint text;
BEGIN
  SELECT c.conname INTO old_constraint FROM pg_constraint c
  WHERE c.conrelid='workflow_integration_jobs'::regclass AND c.contype='u'
    AND (SELECT array_agg(a.attname::text ORDER BY k.ordinality)
         FROM unnest(c.conkey) WITH ORDINALITY k(attnum,ordinality)
         JOIN pg_attribute a ON a.attrelid=c.conrelid AND a.attnum=k.attnum)
        = ARRAY['tenant_id','workflow_instance_id','node_id'];
  IF old_constraint IS NULL THEN RAISE EXCEPTION 'Original integration job identity constraint is missing'; END IF;
  EXECUTE format('ALTER TABLE workflow_integration_jobs DROP CONSTRAINT %I',old_constraint);
END $$;
ALTER TABLE workflow_integration_jobs ADD CONSTRAINT uq_workflow_integration_iteration
  UNIQUE (tenant_id,workflow_instance_id,node_id,iteration_number);
