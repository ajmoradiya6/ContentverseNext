const pendingInvitationKey = 'contentverse.auth.pending-invitation.v1'
const invitationPathPattern = /^\/invite\/[A-Za-z0-9._~-]+$/

export function rememberPendingInvitation(path: string) {
  if (invitationPathPattern.test(path)) {
    window.localStorage.setItem(pendingInvitationKey, path)
  }
}

export function getPendingInvitation(): string | undefined {
  const path = window.localStorage.getItem(pendingInvitationKey)
  if (!path || !invitationPathPattern.test(path)) {
    window.localStorage.removeItem(pendingInvitationKey)
    return undefined
  }
  return path
}

export function clearPendingInvitation() {
  window.localStorage.removeItem(pendingInvitationKey)
}
