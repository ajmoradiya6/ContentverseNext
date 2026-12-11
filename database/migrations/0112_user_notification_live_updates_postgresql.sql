CREATE OR REPLACE FUNCTION notify_contentverse_user_notification_changed()
RETURNS trigger
LANGUAGE plpgsql
AS $$
DECLARE
    changed_tenant_id text;
BEGIN
    changed_tenant_id := COALESCE(NEW.tenant_id, OLD.tenant_id);
    PERFORM pg_notify(
        'contentverse_user_notification_changed',
        json_build_object('tenantId', changed_tenant_id)::text);
    IF TG_OP = 'DELETE' THEN
        RETURN OLD;
    END IF;
    RETURN NEW;
END;
$$;

DROP TRIGGER IF EXISTS user_notifications_live_update ON user_notifications;
CREATE TRIGGER user_notifications_live_update
AFTER INSERT OR UPDATE OR DELETE ON user_notifications
FOR EACH ROW
EXECUTE FUNCTION notify_contentverse_user_notification_changed();

COMMENT ON FUNCTION notify_contentverse_user_notification_changed() IS
    'Signals API notification streams after an inbox changes. The payload contains tenant routing only and never notification content.';
