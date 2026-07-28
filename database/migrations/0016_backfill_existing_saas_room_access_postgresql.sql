-- Existing SaaS content memberships previously had implicit tenant-wide access.
-- Preserve that access during rollout; administrators can narrow it afterward.
UPDATE saas_memberships
SET all_rooms_access = true
WHERE content_role IS NOT NULL
  AND status <> 'Removed'
  AND NOT all_rooms_access
  AND NOT EXISTS (
      SELECT 1 FROM saas_membership_rooms assignment
      WHERE assignment.tenant_id = saas_memberships.tenant_id
        AND assignment.user_id = saas_memberships.user_id);

UPDATE saas_member_invitations
SET all_rooms_access = true
WHERE content_role IS NOT NULL
  AND status = 'Pending'
  AND NOT all_rooms_access
  AND NOT EXISTS (
      SELECT 1 FROM saas_invitation_rooms assignment
      WHERE assignment.invitation_id = saas_member_invitations.invitation_id);
