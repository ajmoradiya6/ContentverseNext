CREATE OR REPLACE FUNCTION notify_contentverse_configuration_changed()
RETURNS trigger AS $$
BEGIN
    PERFORM pg_notify(
        'contentverse_configuration_changed',
        json_build_object(
            'table', TG_TABLE_NAME,
            'tenantId', COALESCE(NEW.tenant_id, OLD.tenant_id),
            'changedAt', now()
        )::text
    );
    RETURN NULL;
END;
$$ LANGUAGE plpgsql;

DROP TRIGGER configuration_values_changed ON configuration_values;

CREATE TRIGGER configuration_values_changed
AFTER INSERT OR UPDATE OR DELETE ON configuration_values
FOR EACH ROW EXECUTE FUNCTION notify_contentverse_configuration_changed();
