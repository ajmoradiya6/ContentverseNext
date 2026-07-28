import type { SaasContentRole, SaasMembershipStatus, SaasRoomAccessScope } from '../types'

export interface CreateSaasInvitationRequest {
  email: string
  displayName?: string
  contentRole?: SaasContentRole
  isTenantAdministrator: boolean
  roomAccessScope: SaasRoomAccessScope
  roomIds: string[]
}

export interface UpdateSaasMemberRequest {
  contentRole?: SaasContentRole
  isTenantAdministrator: boolean
  roomAccessScope: SaasRoomAccessScope
  roomIds: string[]
  status: SaasMembershipStatus
  expectedVersion: number
}
