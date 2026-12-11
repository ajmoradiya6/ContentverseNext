DO $$
BEGIN
    IF EXISTS (
        SELECT 1
        FROM insurance_connector_adapters
        WHERE status = 'Active'
        GROUP BY tenant_id, connection_id
        HAVING count(*) > 1
    ) THEN
        RAISE EXCEPTION
            'Cannot enforce one active insurance adapter per connection while duplicate active adapters exist.';
    END IF;
END $$;

CREATE UNIQUE INDEX ux_insurance_connector_single_active_connection
    ON insurance_connector_adapters(tenant_id, connection_id)
    WHERE status = 'Active';

COMMENT ON INDEX ux_insurance_connector_single_active_connection IS
    'Binds each tenant integration connection to one unambiguous active insurer adapter certification while allowing parallel draft and certified upgrade versions.';
