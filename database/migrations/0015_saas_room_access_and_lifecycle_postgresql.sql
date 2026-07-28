ALTER TABLE rooms
    ADD COLUMN description text NULL;

ALTER TABLE rooms DROP CONSTRAINT rooms_status_check;
ALTER TABLE rooms
    ADD CONSTRAINT rooms_status_check
    CHECK (status IN ('Active', 'Disabled', 'Migrating', 'Archived'));

ALTER TABLE saas_memberships
    ADD COLUMN is_tenant_owner boolean NOT NULL DEFAULT false,
    ADD COLUMN all_rooms_access boolean NOT NULL DEFAULT false;

ALTER TABLE saas_member_invitations
    ADD COLUMN all_rooms_access boolean NOT NULL DEFAULT false;

CREATE TABLE saas_membership_rooms (
    tenant_id text NOT NULL,
    user_id uuid NOT NULL,
    room_id uuid NOT NULL,
    granted_by_user_id uuid NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (tenant_id, user_id, room_id),
    FOREIGN KEY (tenant_id, user_id)
        REFERENCES saas_memberships(tenant_id, user_id) ON DELETE CASCADE,
    FOREIGN KEY (tenant_id, granted_by_user_id)
        REFERENCES users(tenant_id, user_id),
    FOREIGN KEY (room_id)
        REFERENCES rooms(room_id)
);

CREATE INDEX ix_saas_membership_rooms_room
    ON saas_membership_rooms(tenant_id, room_id, user_id);

CREATE TABLE saas_invitation_rooms (
    invitation_id uuid NOT NULL
        REFERENCES saas_member_invitations(invitation_id) ON DELETE CASCADE,
    tenant_id text NOT NULL,
    room_id uuid NOT NULL REFERENCES rooms(room_id),
    created_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (invitation_id, room_id)
);

CREATE INDEX ix_saas_invitation_rooms_tenant
    ON saas_invitation_rooms(tenant_id, room_id);

CREATE FUNCTION validate_saas_room_assignment()
RETURNS trigger
LANGUAGE plpgsql
AS $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM rooms
        WHERE room_id = NEW.room_id
          AND tenant_id = NEW.tenant_id
          AND status <> 'Archived')
    THEN
        RAISE EXCEPTION 'Room assignment must reference a non-archived room in the same tenant.'
            USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END
$$;

CREATE TRIGGER trg_validate_saas_membership_room
BEFORE INSERT OR UPDATE ON saas_membership_rooms
FOR EACH ROW EXECUTE FUNCTION validate_saas_room_assignment();

CREATE TRIGGER trg_validate_saas_invitation_room
BEFORE INSERT OR UPDATE ON saas_invitation_rooms
FOR EACH ROW EXECUTE FUNCTION validate_saas_room_assignment();

CREATE FUNCTION protect_saas_tenant_owner()
RETURNS trigger
LANGUAGE plpgsql
AS $$
BEGIN
    IF OLD.is_tenant_owner
       AND (NOT NEW.is_tenant_owner
            OR NOT NEW.is_tenant_administrator
            OR NEW.status <> 'Active')
    THEN
        RAISE EXCEPTION 'The tenant owner cannot be removed, suspended, or demoted.'
            USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END
$$;

CREATE TRIGGER trg_protect_saas_tenant_owner
BEFORE UPDATE ON saas_memberships
FOR EACH ROW EXECUTE FUNCTION protect_saas_tenant_owner();

UPDATE saas_memberships membership
SET is_tenant_owner = true
WHERE membership.is_tenant_administrator
  AND membership.invited_by_user_id IS NULL
  AND membership.joined_at = (
      SELECT min(candidate.joined_at)
      FROM saas_memberships candidate
      WHERE candidate.tenant_id = membership.tenant_id
        AND candidate.is_tenant_administrator);
