CREATE OR REPLACE FUNCTION reject_workflow_block_template_mutation()
RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'DELETE'
       AND NOT EXISTS (SELECT 1 FROM tenants WHERE tenant_id = OLD.tenant_id) THEN
        RETURN OLD;
    END IF;
    RAISE EXCEPTION 'Workflow block template versions are immutable';
END;
$$;

-- Snapshots stay immutable during normal operation while tenant deletion can use
-- the table's established ON DELETE CASCADE lifecycle.
