DO $$
BEGIN
    IF EXISTS (
        SELECT 1
        FROM repository_access_assignments assignment
        JOIN repository_security_scopes scope
          ON scope.security_scope_id = assignment.security_scope_id
        LEFT JOIN repository_roles role
          ON role.repository_role_id = assignment.repository_role_id
        WHERE scope.tenant_id <> assignment.tenant_id
           OR (assignment.repository_role_id IS NOT NULL
               AND (role.repository_role_id IS NULL
                    OR (role.tenant_id IS NOT NULL AND role.tenant_id <> assignment.tenant_id)))
    ) THEN
        RAISE EXCEPTION 'Repository access assignments contain cross-tenant references.';
    END IF;
END $$;

CREATE OR REPLACE FUNCTION repository_enforce_assignment_tenant_integrity()
RETURNS trigger
LANGUAGE plpgsql
AS $$
DECLARE
    scope_tenant text;
    role_tenant text;
    role_found boolean;
BEGIN
    SELECT tenant_id INTO scope_tenant
    FROM repository_security_scopes
    WHERE security_scope_id = NEW.security_scope_id;

    IF scope_tenant IS NULL OR scope_tenant <> NEW.tenant_id THEN
        RAISE EXCEPTION 'Repository security scope belongs to another tenant.'
            USING ERRCODE = '23514';
    END IF;

    IF NEW.repository_role_id IS NOT NULL THEN
        SELECT true, tenant_id INTO role_found, role_tenant
        FROM repository_roles
        WHERE repository_role_id = NEW.repository_role_id;

        IF NOT COALESCE(role_found, false)
           OR (role_tenant IS NOT NULL AND role_tenant <> NEW.tenant_id) THEN
            RAISE EXCEPTION 'Repository role belongs to another tenant.'
                USING ERRCODE = '23514';
        END IF;
    END IF;

    RETURN NEW;
END;
$$;

DROP TRIGGER IF EXISTS trg_repository_assignment_tenant_integrity
    ON repository_access_assignments;
CREATE TRIGGER trg_repository_assignment_tenant_integrity
BEFORE INSERT OR UPDATE OF security_scope_id, tenant_id, repository_role_id
ON repository_access_assignments
FOR EACH ROW EXECUTE FUNCTION repository_enforce_assignment_tenant_integrity();

COMMENT ON FUNCTION repository_enforce_assignment_tenant_integrity() IS
    'Defense-in-depth tenant boundary for repository scopes and tenant-defined roles.';
