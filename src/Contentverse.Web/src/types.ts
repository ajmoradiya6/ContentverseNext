export type DeploymentMode = 'Saas' | 'OnPremises' | 'Unknown'

export interface OidcRuntimeConfig {
  enabled: boolean
  authority: string
  clientId: string
  scope: string
  redirectUri: string
  postLogoutRedirectUri: string
  tenantIdClaim?: string
}

export interface RuntimeConfig {
  apiBaseUrl: string
  deploymentMode?: DeploymentMode
  oidc: OidcRuntimeConfig
}

export interface WorkspaceSelection {
  tenantId: string
  tenantName: string
  roomId?: string
}

export interface ApplicationUser {
  userId: string
  tenantId: string
  displayName: string
  email: string
  isActive: boolean
  roles: string[]
  externalGroups: string[]
  permissions: string[]
  accessProfiles: ResolvedAccessProfile[]
}

export interface ResolvedAccessProfile {
  accessProfileId: string
  profileCode: string
  displayName: string
  seatPoolId?: string
  seatPoolCode?: string
  priority: number
}

export interface TenantRecord {
  tenantId: string
  displayName: string
  deploymentMode: DeploymentMode
  status: string
}

export interface RoomRecord {
  roomId: string
  tenantId: string
  deploymentId: string
  roomCode: string
  displayName: string
  description?: string
  dataIsolationMode: string
  status: string
  createdAt?: string
  updatedAt?: string
}

export interface SaasRoomOverviewSummary {
  totalRooms: number
  activeRooms: number
  archivedRooms: number
  assignedUsers: number
}

export interface SaasRoomOverviewItem {
  roomId: string
  roomCode: string
  displayName: string
  description?: string
  status: string
  memberCount: number
  documentCount: number
  storageBytes: number
  configurationOverrideCount: number
  createdAt: string
  updatedAt: string
  lastActivityAt: string
}

export interface SaasRoomOverview {
  summary: SaasRoomOverviewSummary
  rooms: SaasRoomOverviewItem[]
}

export type SaasRoomAccessScope = 'None' | 'Selected' | 'AllCurrentAndFuture'

export interface SaasRoomAccessRecord {
  roomId: string
  roomCode: string
  displayName: string
}

export interface WorkspaceBootstrap {
  tenant: TenantRecord
  user: ApplicationUser
  rooms: RoomRecord[]
  administrationExperience: 'Saas' | 'OnPremises'
  capabilities: DeploymentAdministrationCapabilities
}

export interface DeploymentAdministrationCapabilities {
  memberInvitations: boolean
  subscriptionManagement: boolean
  licenseImport: boolean
  groupMappings: boolean
  concurrentSeats: boolean
}

export interface DocumentListItem {
  documentId: string
  roomId?: string
  name: string
  contentType: string
  sizeBytes: number
  status: string
  rowVersion: number
  currentVersionId?: string
  versionNumber?: number
  revisionNumber?: number
  modifiedBy?: string
  createdAt: string
  modifiedAt: string
}

export interface DocumentListPage {
  items: DocumentListItem[]
  total: number
  skip: number
  take: number
}

export interface DocumentArtifact {
  artifactId: string
  artifactType: string
  originalFileName: string
  mediaType: string
  sizeBytes: number
  plaintextSha256: string
  createdAt: string
}

export interface DocumentManifest {
  document: {
    documentId: string
    roomId?: string
    name: string
    contentType: string
    sizeBytes: number
    status: string
    createdAt: string
  }
  version: {
    versionId: string
    versionNumber: number
    revisionNumber: number
    state: string
    comment?: string
    createdBy: string
    createdAt: string
  }
  artifacts: DocumentArtifact[]
}

export interface ViewerRouteDecision {
  allowed: boolean
  provider?: string
  operation: string
  reasonCode: string
  failureReason?: string
}

export interface PermissionRecord {
  permissionCode: string
  displayName: string
  description?: string
  requiredFeatureCode?: string
}

export interface SeatPoolRecord {
  seatPoolId: string
  poolCode: string
  displayName: string
  planCode: string
  seatType: 'Named' | 'Concurrent'
  capacity: number
  assignedOrLeased: number
  status: string
  startsAt: string
  expiresAt?: string
}

export interface AccessProfileRecord {
  accessProfileId: string
  tenantId: string
  profileCode: string
  displayName: string
  description?: string
  seatPoolId?: string
  seatPoolCode?: string
  priority: number
  isSystem: boolean
  isActive: boolean
  version: number
  updatedBy: string
  createdAt: string
  updatedAt: string
  permissions: string[]
}

export interface ExternalGroupMappingRecord {
  mappingId: string
  tenantId: string
  providerId: string
  externalGroupId: string
  externalGroupPath?: string
  accessProfileId: string
  profileCode: string
  priority: number
  isActive: boolean
  version: number
  updatedBy: string
  createdAt: string
  updatedAt: string
}

export interface CanonicalUserRecord {
  userId: string
  displayName: string
  email: string
  isActive: boolean
  createdAt: string
  updatedAt: string
}

export interface NamedSeatAssignmentRecord {
  assignmentId: string
  seatPoolId: string
  userId: string
  userDisplayName: string
  userEmail: string
  assignedByUserId?: string
  assignedAt: string
}

export type SaasSubscriptionStatus = 'Setup' | 'Trialing' | 'Active' | 'PastDue' | 'Suspended' | 'Cancelled'
export type SaasContentRole = 'Member' | 'Viewer'
export type SaasMembershipStatus = 'Active' | 'Suspended' | 'Removed'
export type SaasInvitationStatus = 'Pending' | 'Accepted' | 'Revoked' | 'Expired'

export interface SaasSubscriptionSummary {
  tenantId: string
  planCode: string
  planName: string
  status: SaasSubscriptionStatus
  purchasedSeats: number
  assignedSeats: number
  pendingSeats: number
  availableSeats: number
  currentPeriodStartsAt: string
  currentPeriodEndsAt?: string
  version: number
}

export interface SaasMemberRecord {
  userId: string
  displayName: string
  email: string
  contentRole?: SaasContentRole
  isTenantAdministrator: boolean
  isTenantOwner: boolean
  roomAccessScope: SaasRoomAccessScope
  rooms: SaasRoomAccessRecord[]
  status: SaasMembershipStatus
  version: number
  joinedAt: string
  updatedAt: string
}

export interface SaasInvitationRecord {
  invitationId: string
  email: string
  displayName?: string
  contentRole?: SaasContentRole
  isTenantAdministrator: boolean
  roomAccessScope: SaasRoomAccessScope
  rooms: SaasRoomAccessRecord[]
  status: SaasInvitationStatus
  expiresAt: string
  createdAt: string
  version: number
}

export interface AuditEventRecord {
  auditEventId: string
  userId?: string
  action: string
  entityType: string
  entityId?: string
  succeeded: boolean
  failureReason?: string
  metadata: Record<string, string>
  occurredAt: string
}

export interface SaasAdministrationOverview {
  subscription: SaasSubscriptionSummary
  members: SaasMemberRecord[]
  invitations: SaasInvitationRecord[]
}

export interface BillingPrice {
  provider: string
  planCode: string
  productId: string
  priceId: string
  currency: string
  unitAmountMinor: number
  billingInterval: string
}

export interface SaasBillingOverview {
  subscription: SaasSubscriptionSummary
  price?: BillingPrice
  externalCustomerId?: string
  externalSubscriptionId?: string
  cancelAtPeriodEnd: boolean
  checkoutConfigured: boolean
}

export interface BillingCheckoutSession {
  sessionId: string
  checkoutUrl: string
  expiresAt?: string
}

export interface BillingPortalSession {
  portalUrl: string
}

export interface BillingInvoiceSummary {
  invoiceId: string
  invoiceNumber?: string
  status: string
  currency: string
  amountDueMinor: number
  amountPaidMinor: number
  createdAt: string
  periodStartsAt: string
  periodEndsAt: string
  hostedInvoiceUrl?: string
  invoicePdfUrl?: string
}

export interface BillingSeatChangePreview {
  currentSeats: number
  requestedSeats: number
  currency: string
  amountDueMinor: number
  nextRenewalAt?: string
}

export interface BillingSeatChangeResult {
  subscriptionId: string
  requestedSeats: number
  providerStatus: string
}

export interface SaasOrganizationMembership {
  tenantId: string
  tenantName: string
  subscriptionStatus: SaasSubscriptionStatus
  contentRole?: SaasContentRole
  isTenantAdministrator: boolean
  isTenantOwner: boolean
  organizationStatus: 'Active' | 'PendingDeletion'
  createdAt: string
  scheduledDeletionAt?: string
}

export interface SaasOrganizationDetails {
  tenantId: string
  tenantName: string
  subscriptionStatus: SaasSubscriptionStatus
  organizationStatus: 'Active' | 'PendingDeletion'
  isTenantAdministrator: boolean
  isTenantOwner: boolean
  currentUserId: string
  purchasedSeats: number
  activeMembers: number
  activeRooms: number
  documentCount: number
  createdAt: string
  deletionRequestedAt?: string
  scheduledDeletionAt?: string
}

export interface SaasInvitationPreview {
  invitationId: string
  tenantId: string
  tenantName: string
  email: string
  displayName?: string
  contentRole?: SaasContentRole
  isTenantAdministrator: boolean
  status: SaasInvitationStatus
  expiresAt: string
}
