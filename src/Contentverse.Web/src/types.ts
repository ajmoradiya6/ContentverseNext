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

export type DocumentTypeLifecycleStatus = 'DraftOnly' | 'Active' | 'Archived'
export type DocumentTypeRoomScope = 'OrganizationTemplate' | 'AllRooms' | 'SelectedRooms'
export type DocumentMetadataFieldType =
  | 'Text'
  | 'MultilineText'
  | 'Number'
  | 'Currency'
  | 'Date'
  | 'DateTime'
  | 'Select'
  | 'MultiSelect'
  | 'Checkbox'
  | 'Email'
  | 'User'
  | 'AutoSequence'
export type DocumentFieldUniquenessScope = 'None' | 'Tenant' | 'Room'

export interface DocumentMetadataFieldDefinition {
  fieldId?: string
  fieldKey: string
  label: string
  fieldType: DocumentMetadataFieldType
  ordinal: number
  isRequired: boolean
  isSearchable: boolean
  isSensitive: boolean
  uniquenessScope: DocumentFieldUniquenessScope
  defaultValue?: string
  options: string[]
  helpText?: string
  isRetired: boolean
}

export interface DocumentTypeSummary {
  documentTypeId: string
  typeCode: string
  name: string
  description?: string
  lifecycleStatus: DocumentTypeLifecycleStatus
  roomScope: DocumentTypeRoomScope
  fieldCount: number
  roomCount: number
  updatedAt: string
}

export interface DocumentTypeDefinition {
  documentTypeId: string
  tenantId: string
  typeCode: string
  lifecycleStatus: DocumentTypeLifecycleStatus
  rowVersion: number
  name: string
  description?: string
  iconKey?: string
  roomScope: DocumentTypeRoomScope
  namingPattern?: string
  allowMultipleFiles: boolean
  maximumDocumentSizeBytes?: number
  defaultWorkflowId?: string
  roomIds: string[]
  fields: DocumentMetadataFieldDefinition[]
  createdAt: string
  updatedAt: string
}

export interface SaveDocumentTypeDraftRequest {
  typeCode: string
  name: string
  description?: string
  iconKey?: string
  roomScope: DocumentTypeRoomScope
  namingPattern?: string
  allowMultipleFiles: boolean
  maximumDocumentSizeBytes?: number
  defaultWorkflowId?: string
  roomIds: string[]
  fields: DocumentMetadataFieldDefinition[]
  rowVersion?: number
}

export interface AvailableDocumentType {
  documentTypeId: string
  typeCode: string
  name: string
  description?: string
  iconKey?: string
  namingPattern?: string
  allowMultipleFiles: boolean
  maximumDocumentSizeBytes?: number
  rowVersion: number
  workflows: DocumentTypeWorkflowAssignment[]
  fields: Omit<DocumentMetadataFieldDefinition, 'isRetired'>[]
}

export type CaptureSourceKind = 'DesktopAgent' | 'NetworkScanner' | 'WatchedFolder' | 'Email' | 'Api' | 'Mobile'
export type CaptureSessionStatus = 'Open' | 'Queued' | 'Processing' | 'NeedsReview' | 'Completed' | 'Failed' | 'Expired' | 'Duplicate'
export type CaptureCandidateStatus = 'Detected' | 'Completed' | 'NeedsReview'

export interface CaptureProfile {
  profileId: string
  tenantId: string
  name: string
  sourceKind: CaptureSourceKind
  roomId: string
  folderId?: string
  documentTypeId: string
  workflowId?: string
  documentNamePattern: string
  destinationPathPattern?: string
  defaultMetadata: Record<string, string | null>
  scannerSettings: Record<string, string>
  automaticProcessingThreshold: number
  isEnabled: boolean
  rowVersion: number
  createdAt: string
  updatedAt: string
}

export interface CloudImportConnector {
  connectorId: string
  tenantId: string
  name: string
  providerType: 'ObjectCatalog' | 'GoogleDrive'
  catalogUri: string
  rootPrefix: string
  authenticationMode: 'None' | 'Bearer' | 'Header' | 'OAuth2'
  authenticationHeader?: string
  secretReference?: string
  defaultCaptureProfileId?: string
  isEnabled: boolean
  lastTestedAt?: string
  lastSucceededAt?: string
  lastError?: string
  rowVersion: number
  createdAt: string
  updatedAt: string
}

export interface CloudImportWatch {
  watchId: string
  tenantId: string
  connectorId: string
  name: string
  prefix: string
  captureProfileId: string
  intervalMinutes: number
  isEnabled: boolean
  nextRunAt?: string
  lastRunAt?: string
  lastError?: string
  failureCount: number
  lastSucceededAt?: string
  continuationCursor?: string
  leaseExpiresAt?: string
  lastExecutionId?: string
  rowVersion: number
  createdAt: string
  updatedAt: string
}

export interface CloudObjectCatalogItem {
  key: string
  name: string
  sizeBytes: number
  mediaType: 'application/pdf' | 'image/jpeg' | 'image/png' | 'image/tiff'
  updatedAt?: string
  downloadUri: string
  sha256?: string
}

export interface CloudObjectCatalogPage {
  items: CloudObjectCatalogItem[]
  nextCursor?: string
}

export type IntegrationExecutionStatus = 'Processing' | 'Succeeded' | 'PartiallySucceeded' | 'RetryScheduled' | 'DeadLettered'

export interface IntegrationExecution {
  executionId: string
  tenantId: string
  providerCode: string
  sourceType: string
  sourceId: string
  trigger: 'Schedule' | 'Manual' | 'Webhook' | 'Retry'
  status: IntegrationExecutionStatus
  attempt: number
  maximumAttempts: number
  discoveredCount: number
  succeededCount: number
  skippedCount: number
  failedCount: number
  continuationCursor?: string
  errorCode?: string
  errorMessage?: string
  workerId: string
  startedAt: string
  completedAt?: string
  nextRetryAt?: string
  createdAt: string
}

export interface IntegrationExecutionHealth {
  processing: number
  retryScheduled: number
  deadLettered: number
  succeededLast24Hours: number
  failedItemsLast24Hours: number
  lastSucceededAt?: string
  lastFailedAt?: string
}

export interface CaptureWatchEnrollment {
  watchId: string
  tenantId: string
  profileId: string
  createdBy: string
  isEnabled: boolean
  lastHeartbeatAt?: string
  lastError?: string
  createdAt: string
  updatedAt: string
}

export interface CaptureSession {
  sessionId: string
  tenantId: string
  profileId: string
  sourceKind: CaptureSourceKind
  roomId: string
  folderId?: string
  documentTypeId: string
  documentTypeRowVersion: number
  workflowId?: string
  workflowVersionNumber?: number
  documentNamePattern: string
  destinationPathPattern?: string
  defaultMetadata: Record<string, string | null>
  scannerSettings: Record<string, string>
  automaticProcessingThreshold: number
  initiatedBy: string
  status: CaptureSessionStatus
  expectedPageCount?: number
  pageCount: number
  totalBytes: number
  documentId?: string
  failureCode?: string
  failureMessage?: string
  automationConfidence?: number
  automationResultJson?: string
  reviewApproved: boolean
  expiresAt: string
  createdAt: string
  updatedAt: string
  completedAt?: string
}

export interface CaptureSessionCreated {
  session: CaptureSession
  agentToken: string
  launchUri: string
}

export interface CaptureProcessingProgress {
  sessionId: string
  tenantId: string
  stage: string
  currentItem?: string
  completedItems: number
  totalItems: number
  updatedAt: string
}

export interface ActiveCaptureSession {
  session: CaptureSession
  progress: CaptureProcessingProgress
}

export interface CaptureInboxPage {
  pageId: string
  ordinal: number
  fileName: string
  mediaType: string
  sizeBytes: number
  capturedAt: string
}

export interface CaptureInboxItem {
  session: CaptureSession
  profileName: string
  sourceName: string
  pages: CaptureInboxPage[]
  isHeld: boolean
  retainUntil: string
}

export interface CaptureManifestBatch {
  manifestBatchId: string
  tenantId: string
  externalBatchId: string
  schemaVersion: string
  roomId: string
  documentTypeId: string | null
  initiatedBy: string
  status: 'Ready' | 'Processing' | 'NeedsReview' | 'Completed' | 'CompletedWithErrors' | 'Failed'
  documentCount: number
  fileCount: number
  readyCount: number
  activeCount: number
  needsReviewCount: number
  completedCount: number
  failedCount: number
  createdAt: string
  updatedAt: string
}

export interface CaptureManifestItem {
  manifestItemId: string
  manifestBatchId: string
  externalDocumentId: string
  ordinal: number
  documentName: string
  documentTypeId: string
  fileCount: number
  sessionId?: string
  documentId?: string
  status: CaptureSessionStatus | 'Ready'
  failureCode?: string
  failureMessage?: string
  createdAt: string
  updatedAt: string
}

export interface CaptureManifestBatchDetails {
  batch: CaptureManifestBatch
  items: CaptureManifestItem[]
}

export interface CaptureManifestBatchCreated {
  batch: CaptureManifestBatch
  alreadyExisted: boolean
}

export interface CaptureWorkstationPage {
  pageId: string
  ordinal: number
  fileName: string
  mediaType: string
  sizeBytes: number
  plaintextSha256: string
  capturedAt: string
}

export interface CaptureOperationsHealth {
  open: number
  queued: number
  processing: number
  needsReview: number
  completed: number
  failed: number
  pagesCaptured: number
  bytesCaptured: number
  expired: number
  stagingObjectCount: number
  stagingBytes: number
  cleanupFailureCount: number
  activeCleanupLeaseCount: number
  staleProcessingCount: number
  overdueOpenCount: number
  watchErrorCount: number
  oldestStagingAt?: string
  healthAlertActive: boolean
  healthAlertActivatedAt?: string
  healthAlertLastNotificationAt?: string
  sampledAt: string
}

export interface CaptureSeparatorDirectives {
  documentType?: string
  profile?: string
  values: Record<string, string>
}

export interface CaptureDocumentCandidate {
  candidateId: string
  tenantId: string
  sessionId: string
  ordinal: number
  pageOrdinals: number[]
  separatorPageOrdinal?: number
  directives: CaptureSeparatorDirectives
  confidence: number
  extractedMetadata: Record<string, string | null>
  metadataOverrides: Record<string, string | null>
  extractionConfidence?: number
  extractionResultJson?: string
  documentTypeId?: string
  documentTypeRowVersion?: number
  classificationConfidence?: number
  classificationResultJson?: string
  status: CaptureCandidateStatus
  documentId?: string
  createdAt: string
  updatedAt: string
}

export type WorkflowLifecycleStatus = 'DraftOnly' | 'Active' | 'Archived'
export type WorkflowVersionStatus = 'Draft' | 'Active' | 'Superseded'
export type WorkflowRoomScope = 'OrganizationTemplate' | 'AllRooms' | 'SelectedRooms'
export type WorkflowTriggerMode = 'Automatic' | 'Conditional' | 'Manual'
export type WorkflowManualStartPermission = 'RoomMembers' | 'DocumentManagers' | 'TenantAdministrators'
export type WorkflowTaskQueueState = 'New' | 'Opened' | 'Review'
export type WorkflowNodeType =
  | 'Start'
  | 'HumanTask'
  | 'Approval'
  | 'Decision'
  | 'InsuranceClaimDecision'
  | 'ParallelSplit'
  | 'ParallelJoin'
  | 'SetMetadata'
  | 'ChangeDocumentStatus'
  | 'MoveDocument'
  | 'AssignOwner'
  | 'Notification'
  | 'Timer'
  | 'Escalation'
  | 'ResolveParticipant'
  | 'UpdateParticipant'
  | 'ExternalRequest'
  | 'EvidenceRequirement'
  | 'WaitForEvidence'
  | 'ValidateEvidence'
  | 'RequestCorrection'
  | 'SendEmail'
  | 'SendSms'
  | 'GenerateDocument'
  | 'OcrClassificationExtraction'
  | 'RequestSignature'
  | 'IntegrationAction'
  | 'WebhookApiCall'
  | 'SlaGate'
  | 'AddSupportingFile'
  | 'End'
  | 'RepeatUntil'

export interface WorkflowNodeDefinition {
  nodeId: string
  nodeKey: string
  name: string
  nodeType: WorkflowNodeType
  positionX: number
  positionY: number
  configuration: Record<string, string>
}

export type InsuranceClaimDecisionPolicyStatus = 'Draft' | 'Active' | 'Superseded' | 'Archived'
export type InsuranceClaimDecisionOutcome = 'Proceed' | 'ManualReview' | 'Reject'

export interface InsuranceClaimDecisionPolicyDefinition {
  requirePolicyInForce: boolean
  requireCoverageConfirmation: boolean
  duplicateReviewScore: number
  duplicateRejectScore: number
  fraudReviewScore: number
  fraudRejectScore: number
  automaticallyRejectHighConfidenceDuplicates: boolean
  automaticallyRejectHighFraudRisk: boolean
  requireReserveWithinAuthority: boolean
  requirePaymentWithinAuthority: boolean
  maximumAutomaticPaymentAmount?: number
  allowedCurrencies: string[]
  paymentEligibleClaimStatuses: string[]
  requirePaymentBusinessApprovalReference: boolean
  automaticRejectionApprovalReference?: string
}

export interface InsuranceClaimDecisionPolicy {
  policyId: string
  tenantId: string
  policyCode: string
  versionNumber: number
  name: string
  description?: string
  status: InsuranceClaimDecisionPolicyStatus
  definition: InsuranceClaimDecisionPolicyDefinition
  version: number
  createdBy: string
  updatedBy: string
  createdAt: string
  updatedAt: string
  activatedAt?: string
}

export interface InsuranceClaimDimensionDecision {
  dimension: 'Coverage' | 'Duplicate' | 'FraudRisk' | 'ReserveAuthority' | 'PaymentAuthority'
  outcome: InsuranceClaimDecisionOutcome
  decisionCode: string
  observedValue?: number
  threshold?: number
}

export interface InsuranceClaimDecision {
  decisionId: string
  tenantId: string
  policyId: string
  policyCode: string
  policyVersionNumber: number
  contextSha256: string
  outcome: InsuranceClaimDecisionOutcome
  dimensions: InsuranceClaimDimensionDecision[]
  claimId?: string
  documentId?: string
  workflowInstanceId?: string
  evaluatedBy: string
  evaluatedAt: string
}

export interface WorkflowEdgeDefinition {
  edgeId: string
  sourceNodeId: string
  targetNodeId: string
  label?: string
  condition?: string
  waypoints?: { x: number; y: number }[]
}

export interface WorkflowGraphDefinition {
  nodes: WorkflowNodeDefinition[]
  edges: WorkflowEdgeDefinition[]
  authoring?: WorkflowAuthoringMetadata
  requirements?: WorkflowRequirementsDefinition
}

export type WorkflowRequirementKind = 'InformationUpdate' | 'Document' | 'Answer' | 'Confirmation' | 'InternalTask' | 'Approval' | 'Signature' | 'IntegrationResult'
export type WorkflowRequirementCompletion = 'Submitted' | 'Accepted' | 'Completed' | 'Approved' | 'Signed' | 'Succeeded'
export interface WorkflowRequirementDefinition {
  requirementId: string
  name: string
  kind: WorkflowRequirementKind
  required: boolean
  completion: WorkflowRequirementCompletion
  instructions?: string | null
  field?: { documentTypeId: string; fieldId: string } | null
  sourceNodeId?: string | null
  usePrimaryFile?: boolean
}

export interface WorkflowRequirementProgress {
  requirementId: string
  listId: string
  listName: string
  name: string
  kind: WorkflowRequirementKind
  completion: WorkflowRequirementCompletion
  required: boolean
  status: 'Missing' | 'AwaitingReview' | 'Accepted' | 'Completed' | 'ChangesRequested'
  rowVersion: number
  documentRowVersion: number
  instructions?: string
  reason?: string
  responseText?: string
  canSubmit: boolean
  canReview: boolean
  contentItemId?: string
}
export interface WorkflowRequirementList {
  listId: string
  name: string
  items: WorkflowRequirementDefinition[]
  beforeNodeId?: string | null
}
export interface WorkflowRequirementsDefinition {
  version: number
  lists: WorkflowRequirementList[]
  bindings: { nodeId: string; listId: string; requirementIds: string[]; purpose: 'Fulfil' | 'Review' | 'Check' }[]
}
export interface WorkflowRequirementTypeOption {
  kind: WorkflowRequirementKind
  label: string
  description: string
  completionRules: WorkflowRequirementCompletion[]
}

export interface WorkflowBlockInstance {
  blockInstanceId: string
  blockType: string
  blockVersion: number
  name: string
  nodeIds: string[]
  entryNodeId: string
  exitNodeIds: string[]
  configuration: Record<string, string>
}

export interface WorkflowBlockTemplateContent {
  nodes: WorkflowNodeDefinition[]
  edges: WorkflowEdgeDefinition[]
  entryNodeId: string
  exitNodeIds: string[]
}

export interface WorkflowBlockTemplate {
  templateId: string
  tenantId: string
  templateCode: string
  name: string
  description?: string
  version: number
  content: WorkflowBlockTemplateContent
  createdBy: string
  createdAt: string
}

export interface WorkflowAuthoringMetadata {
  version: number
  guidedAnswers: { questionKey: string; answerJson: string }[]
  blocks: WorkflowBlockInstance[]
  generatedFingerprints: Record<string, string>
}

export interface GuidedWorkflowGenerationRequest {
  version: number
  name: string
  triggerDescription: string
  collectionDescription: string
  assignmentMode: string
  userIds: string[]
  groupId?: string
  completionRule: string
  minimumCompletions?: number
  requiredPercentage?: number
  approvalRequired: boolean
  repeatWhenUnsuccessful: boolean
  maximumIterations: number
  overallDeadline: string
  delayBetweenIterations?: string
  reminderInterval?: string
  maximumReminders: number
  integrationDescription?: string
  completionDescription: string
  reusableBlockTemplateId?: string
  incompleteAction: string
  rejectedAction: string
  limitReachedAction: string
  integrationConnectionId?: string
  integrationOperationKey?: string
}

export interface GuidedWorkflowGenerationResult {
  graph: WorkflowGraphDefinition
  plainLanguageSummary: string
  validationErrors: WorkflowValidationError[]
}

export interface WorkflowSimulationStep {
  sequence: number
  nodeId: string
  nodeName: string
  nodeType: WorkflowNodeType
  detail: string
}

export interface WorkflowSimulationResult {
  completed: boolean
  steps: WorkflowSimulationStep[]
  problems: string[]
}

export interface WorkflowSummary {
  workflowId: string
  workflowCode: string
  name: string
  description?: string
  lifecycleStatus: WorkflowLifecycleStatus
  roomScope: WorkflowRoomScope
  activeVersion?: number
  draftVersion?: number
  rowVersion: number
  updatedAt: string
}

export interface WorkflowDefinition extends WorkflowSummary {
  tenantId: string
  versionNumber: number
  versionStatus: WorkflowVersionStatus
  roomIds: string[]
  graph: WorkflowGraphDefinition
  createdAt: string
}

export interface WorkflowVersionSummary {
  versionNumber: number
  versionStatus: WorkflowVersionStatus
  createdAt: string
  updatedAt: string
}

export interface WorkflowValidationError {
  code: string
  path: string
  message: string
}

export interface WorkflowSafetyWarning {
  code: string
  path: string
  message: string
}

export interface WorkflowValidationResult {
  isValid: boolean
  errors: WorkflowValidationError[]
  warnings: WorkflowSafetyWarning[]
}

export type WorkflowInstanceStatus = 'Running' | 'Completed' | 'Failed' | 'Cancelled'
export type WorkflowWorkItemStatus = 'Waiting' | 'Open' | 'Completed' | 'Cancelled'

export interface WorkflowInstance {
  workflowInstanceId: string
  tenantId: string
  roomId: string
  documentId: string
  documentName: string
  documentTypeId: string
  workflowId: string
  workflowVersionNumber: number
  workflowName: string
  status: WorkflowInstanceStatus
  currentNodeId?: string
  currentNodeName?: string
  rowVersion: number
  startedBy: string
  startedAt: string
  updatedAt: string
  completedAt?: string
  finalOutcome?: 'Completed' | 'Approved' | 'Rejected' | 'ChangesRequested'
  currentIteration: number
}

export interface WorkflowWorkItem {
  workItemId: string
  workflowInstanceId: string
  documentId: string
  documentName: string
  roomId: string
  workflowName: string
  workflowId: string
  workflowVersionNumber: number
  nodeId: string
  nodeName: string
  nodeType: 'HumanTask' | 'Approval'
  assignedUserId?: string
  assignedRole?: string
  status: WorkflowWorkItemStatus
  createdAt: string
  dueAt?: string
  completedAt?: string
  outcome?: string
  comment?: string
  rowVersion: number
  queueState: WorkflowTaskQueueState
  openedAt?: string
  reviewMarkedAt?: string
  signatureRequired: boolean
  requiredSignatureFields: string[]
  signatureSatisfied: boolean
  signedAt?: string
  signatureRequiredOutcomes: string[]
  rejectionReasonRequired: boolean
  signedOutcome?: string
  iterationNumber: number
  workItemPurpose: 'Normal' | 'Resubmission'
  resumeNodeId?: string
  requestChangesEnabled: boolean
  requestChangesTarget?: 'Originator' | 'Node'
  requestChangesTargetNodeId?: string
  allowedActions: string[]
  actionLabels: Record<string, string>
  commentVisibility: 'Participants' | 'ParticipantsAndAdministrators' | 'AllDocumentUsers' | 'AdministratorsOnly'
  previousParticipantNotifications: 'Never' | 'OnResubmission' | 'OnEveryDecision'
  inputDocumentVersionId?: string
  completedDocumentVersionId?: string
  instructions?: string
}

export interface WorkflowTaskSignatureEvidence {
  signatureEvidenceId: string
  workItemId: string
  documentVersionId: string
  artifactId: string
  artifactSha256: string
  signedBy: string
  intent: string
  signedOutcome: string
  fieldNames: string[]
  fieldSnapshot: WorkflowSignatureFieldSnapshot[]
  signedAt: string
}

export interface WorkflowSignatureFieldSnapshot {
  name: string
  fieldType: 'SignatureField' | 'InitialField'
  pageNumber: number
  completed: boolean
}

export interface UserSignatureAsset {
  kind: 'Signature' | 'Initials'
  mediaType: string
  sizeBytes: number
  sha256: string
  updatedAt: string
}

export interface UserSignatureProfile {
  userId: string
  signature?: UserSignatureAsset
  initials?: UserSignatureAsset
  rowVersion: number
  updatedAt: string
}

export interface BulkWorkflowTaskCompletionResult {
  completed: WorkflowWorkItem[]
  compatibilityKey: string
}

export interface WorkflowTransition {
  transitionId: string
  workflowInstanceId: string
  sourceNodeId?: string
  sourceNodeName?: string
  targetNodeId: string
  targetNodeName: string
  transitionKind: string
  outcome?: string
  condition?: string
  actorUserId?: string
  occurredAt: string
  iterationNumber: number
}

export interface WorkflowInstanceDetails {
  instance: WorkflowInstance
  workItems: WorkflowWorkItem[]
  transitions: WorkflowTransition[]
  slaActions: WorkflowSlaActionHistory[]
  comments: WorkflowCommentActivity[]
  terminationPolicy: 'Disabled' | 'Initiator' | 'Participants' | 'TenantAdministrators'
  terminationReasonRequired: boolean
}

export interface DocumentWorkflowProjection {
  documentId: string
  roomId: string
  workflowInstanceId?: string
  workflowStatus?: string
  workflowStageKey?: string
  workflowStageName?: string
  ownerUserId?: string
  currentAssignee?: string
  dueAt?: string
  slaState?: string
  evidenceTotal: number
  evidenceAccepted: number
  missingEvidenceCount: number
  externalResponseStatus?: string
  lastExternalContactAt?: string
  workflowStartedAt?: string
  workflowCompletedAt?: string
  projectionVersion: number
  updatedAt: string
}

export interface WorkflowDocumentParticipant {
  participantId: string
  roleCode: string
  roleName: string
  participantType: 'Person' | 'Organization'
  displayName: string
  organizationName?: string
  preferredChannel: 'Email' | 'Sms' | 'None'
  languageCode?: string
  timeZoneId?: string
  verificationStatus: string
  consentStatus: string
  isActive: boolean
}

export interface WorkflowEvidenceRequirementSummary {
  evidenceRequirementId: string
  requirementCode: string
  label: string
  responsibleRoleCode?: string
  responsibleParticipantId?: string
  minimumFileCount: number
  maximumFileCount: number
  state: string
  dueAt?: string
  decisionReason?: string
  files: { evidenceFileId: string; contentItemId: string; itemVersionId: string; reviewState: string }[]
}

export interface UnifiedDocumentWorkflowWork {
  projection?: DocumentWorkflowProjection
  participants: WorkflowDocumentParticipant[]
  evidenceRequirements: WorkflowEvidenceRequirementSummary[]
  externalRequests: { externalRequestId: string; requestKind: string; state: string; dueAt?: string; expiresAt: string; reminderCount: number; maximumReminders: number }[]
  communications: { communicationDeliveryId: string; channel: string; state: string; attemptCount: number; lastErrorCode?: string; createdAt: string; deliveredAt?: string }[]
  supportingFiles: { supportingFileLinkId: string; contentItemId: string; itemVersionId: string; sourceKind: string; destination: string; name: string; mediaType: string; createdAt: string }[]
}

export interface WorkflowCommentActivity {
  commentId: string
  workflowInstanceId: string
  workItemId: string
  nodeId: string
  nodeName: string
  iterationNumber: number
  commentText: string
  visibility: string
  createdBy: string
  createdAt: string
}

export interface WorkflowSlaActionHistory {
  historyId: string
  workflowInstanceId: string
  taskGroupId: string
  slaActionId: string
  nodeId: string
  nodeName: string
  actionType: 'Reminder' | 'Notify' | 'Reassign' | 'Escalation' | 'AutoApprove' | 'AutoReject' | 'Terminate'
  iterationNumber: number
  outcome?: string
  reason?: string
  configuredBy: string
  executedBy: string
  occurredAt: string
}

export interface WorkflowTaskScheduleItem {
  actionType: 'Reminder' | 'Notify' | 'Reassign' | 'Escalation' | 'AutoApprove' | 'AutoReject' | 'Terminate'
  dueAt: string
  status: 'Pending' | 'Processing' | 'Completed' | 'Failed' | 'Cancelled'
}

export interface WorkflowWaitingState {
  actionType: string
  nodeName: string
  resumeAt: string
  iterationNumber: number
}

export interface WorkflowPendingTask {
  workItemId: string
  nodeName: string
  assignedUserId?: string
  assigneeName?: string
  assignedRole?: string
  dueAt?: string
  iterationNumber: number
}

export interface DocumentWorkPanelData {
  backgroundResults?: { jobKind: string; jobId: string; nodeId: string; name: string; confirmedOutcome?: string }[]
  canConfirmBackgroundResults?: boolean
  backgroundStopNotice?: string
  requirements?: WorkflowRequirementProgress[]
  workflow: WorkflowInstanceDetails
  activeTask?: WorkflowWorkItem
  taskSchedule: WorkflowTaskScheduleItem[]
  waitingState?: WorkflowWaitingState
  pendingTasks: WorkflowPendingTask[]
  canTerminate: boolean
  canUseConnectedApps: boolean
  canShareConnectedApps: boolean
  terminationReasonRequired: boolean
  supportingFilesAllowed: boolean
}

export interface WorkflowRuntimeSummary {
  instance: WorkflowInstance
  openTaskCount: number
  failedActionCount: number
  pendingActionCount: number
  failedNotificationCount: number
  queuedNotificationCount: number
  deliveredNotificationCount: number
  deadLetteredNotificationCount: number
  failureCode?: string
  failureMessage?: string
}

export interface WorkflowRuntimeHealth {
  pendingStartCount: number
  pendingActionCount: number
  pendingSlaCount: number
  pendingWorkflowNotificationCount: number
  queuedEmailCount: number
  failedCount: number
  deadLetteredEmailCount: number
  activeLeaseCount: number
  staleLeaseCount: number
  oldestPendingAt?: string
  sampledAt: string
}

export interface WorkflowAutomationHealth {
  evidencePendingCount: number
  evidenceDeadLetteredCount: number
  integrationPendingCount: number
  integrationAwaitingCallbackCount: number
  integrationExpiredCallbackCount: number
  integrationNeedsResolutionCount: number
  insuranceContractFailureCount: number
  insuranceActiveAdapterCount: number
  insuranceAdapterAttentionCount: number
  insuranceCertificationExpiringCount: number
  insuranceCertificationExpiredCount: number
  insuranceConfigurationChangedCount: number
  insuranceContractOutdatedCount: number
  nextInsuranceCertificationExpiryAt: string | null
  generationPendingCount: number
  generationNeedsResolutionCount: number
  signaturePendingCount: number
  signatureNeedsAttentionCount: number
  communicationPendingCount: number
  communicationDeadLetteredCount: number
  projectionPendingCount: number
  projectionDeadLetteredCount: number
  activeLeaseCount: number
  staleLeaseCount: number
  oldestPendingAt?: string
  sampledAt: string
}

export interface WorkflowPilotMetrics {
  windowFrom: string
  windowTo: string
  workflowActivationCount: number
  medianConfigurationSeconds: number | null
  workflowInstanceCount: number
  completedWorkflowCount: number
  completedWithoutRepairCount: number
  completionWithoutRepairRate: number | null
  averageManualTouchesPerDocument: number | null
  externalRequestCount: number
  externalRequestDeliveredCount: number
  externalRequestCompletedCount: number
  externalDeliveryRate: number | null
  externalCompletionRate: number | null
  automatedReminderCount: number
  evidenceRequirementWithSubmissionCount: number
  firstSubmissionCompleteEvidenceCount: number
  firstSubmissionEvidenceCompletenessRate: number | null
  rejectedEvidenceRequirementCount: number
  correctedEvidenceRequirementCount: number
  evidenceRejectionRate: number | null
  evidenceCorrectionRate: number | null
  medianExternalWaitSeconds: number | null
  medianWorkflowDurationSeconds: number | null
  slaMeasuredWorkItemCount: number
  slaBreachedWorkItemCount: number
  slaBreachRate: number | null
  projectionProcessedCount: number
  medianProjectionLatencySeconds: number | null
  projectionDeadLetterCount: number
  integrationJobCount: number
  integrationRetriedCount: number
  integrationNeedsResolutionCount: number
  integrationRetryRate: number | null
  integrationNeedsResolutionRate: number | null
  externalMeasurementsRequired: string[]
  sampledAt: string
}

export type WorkflowAutomationJobKind = 'EvidenceProcessing' | 'Integration' | 'Generation' | 'Signature' | 'Communication' | 'SearchProjection'
export interface WorkflowAutomationJobSummary {
  jobKind: WorkflowAutomationJobKind
  jobId: string
  documentId: string
  workflowInstanceId?: string
  status: string
  attemptCount: number
  maximumAttempts?: number
  lastErrorCode?: string
  availableAt: string
  lockedAt?: string
  leaseExpiresAt?: string
  callbackExpiresAt?: string
  createdAt: string
}

export interface WorkflowNotificationTemplate {
  templateKey: string
  name: string
  subjectTemplate: string
  bodyTemplate: string
  bodyFormat: 'PlainText' | 'Html'
  rowVersion: number
  updatedAt: string
}

export type AdvancedSearchOperator =
  | 'Equals'
  | 'NotEquals'
  | 'Contains'
  | 'StartsWith'
  | 'GreaterThan'
  | 'GreaterThanOrEqual'
  | 'LessThan'
  | 'LessThanOrEqual'
  | 'IsTrue'
  | 'IsFalse'
  | 'ContainsAny'
  | 'IsEmpty'
  | 'IsNotEmpty'

export interface AdvancedSearchField {
  documentTypeId: string
  documentTypeName: string
  fieldKey: string
  label: string
  fieldType: DocumentMetadataFieldType
  options: string[]
  category?: 'Document' | 'Workflow' | 'Participants' | 'Evidence' | 'Communication' | string
  isSystemManaged?: boolean
}

export interface AdvancedSearchFieldCriterion {
  fieldKey: string
  operator: AdvancedSearchOperator
  value?: string
}

export interface AdvancedSearchCriteria {
  roomId: string
  documentTypeId?: string
  name?: string
  status?: string
  createdFrom?: string
  createdTo?: string
  fields: AdvancedSearchFieldCriterion[]
  keyword?: string
  scope?: 'PropertiesAndIndexFields' | 'DocumentContent' | 'All'
}

export interface AdvancedSearchRequest {
  criteria: AdvancedSearchCriteria
  skip: number
  take: number
}

export interface SavedAdvancedSearch {
  savedSearchId: string
  name: string
  criteria: AdvancedSearchCriteria
  rowVersion: number
  createdAt: string
  updatedAt: string
}

export interface SaveWorkflowDraftRequest {
  workflowCode: string
  name: string
  description?: string
  roomScope: WorkflowRoomScope
  roomIds: string[]
  graph: WorkflowGraphDefinition
  rowVersion?: number
}

export interface DocumentTypeWorkflowAssignment {
  documentTypeId: string
  workflowId: string
  workflowVersionNumber: number
  workflowName: string
  triggerMode: WorkflowTriggerMode
  triggerSummary: string
  manualStartPermission: WorkflowManualStartPermission
  assignedAt: string
}

export interface WorkflowStartEligibility {
  documentId: string
  workflowId: string
  workflowVersionNumber: number
  workflowName: string
  triggerMode: WorkflowTriggerMode
  triggerSummary: string
  manualStartPermission: WorkflowManualStartPermission
  hasStarted: boolean
  workflowInstanceId?: string
  canStartManually: boolean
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
  folderId?: string
  documentTypeId?: string
  documentTypeCode?: string
  documentTypeName?: string
  customFieldValues?: Record<string, string | null>
  workflowStatus?: string
  workflowStage?: string
  workflowDueAt?: string
  workflowSlaState?: string
  missingEvidenceCount?: number
  workflowOwnerUserId?: string
  workflowCurrentAssignee?: string
  evidenceTotal?: number
  evidenceAccepted?: number
  externalResponseStatus?: string
  lastExternalContactAt?: string
  lastActivityAt?: string
}

export interface DocumentListPage {
  items: DocumentListItem[]
  total: number
  skip: number
  take: number
}

export interface RepositoryFolder {
  folderId: string
  roomId: string
  parentFolderId?: string
  name: string
  status: 'Active' | 'Archived'
  rowVersion: number
  createdBy: string
  createdAt: string
  updatedAt: string
  childFolderCount: number
  documentCount: number
}

export interface RepositoryBreadcrumb {
  folderId: string
  name: string
}

export interface RepositoryFolderOption {
  folderId: string
  path: string
}

export interface RepositoryWorkspacePage {
  folders: RepositoryFolder[]
  documents: DocumentListItem[]
  breadcrumbs: RepositoryBreadcrumb[]
  totalDocuments: number
  skip: number
  take: number
}

export interface RepositoryColumnField {
  fieldId: string
  documentTypeId: string
  documentTypeCode: string
  documentTypeName: string
  fieldKey: string
  label: string
  fieldType: DocumentMetadataFieldType
  isSensitive: boolean
}

export interface RepositoryColumnFieldPage {
  items: RepositoryColumnField[]
  total: number
  skip: number
  take: number
}

export type RepositoryListSortDirection = 'asc' | 'desc'

export interface RepositoryListColumnLayout {
  key: string
  width: number
}

export interface RepositoryListLayout {
  version: 1
  columns: RepositoryListColumnLayout[]
  sort?: {
    key: string
    direction: RepositoryListSortDirection
  }
}

export interface RepositoryListLayoutResolution {
  layout?: RepositoryListLayout
  sourceKind: 'Default' | 'Room' | 'Folder'
  sourceFolderId?: string
  sourceName?: string
  hasLocalOverride: boolean
  localVersion: number
}

export interface ResolvedUserPreference {
  preferenceKey: string
  valueType: string
  value: unknown
  source: string
  version: number
  updatedAt?: string
}

export interface UserPreferenceSet {
  userId: string
  tenantId: string
  roomId?: string
  values: ResolvedUserPreference[]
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
    rowVersion: number
    roomId?: string
    name: string
    contentType: string
    sizeBytes: number
    status: string
    createdAt: string
    documentTypeId?: string
    documentTypeCode?: string
    documentTypeName?: string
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
  classification?: {
    documentTypeId: string
    documentTypeCode: string
    documentTypeName: string
    documentTypeRowVersion: number
    metadata: {
      fieldId: string
      fieldKey: string
      label: string
      fieldType: string
      valueJson?: string
      isSearchable: boolean
      isSensitive: boolean
      uniquenessScope: string
    }[]
  }
}

export interface WorkflowStageFieldPolicy {
  fieldKey: string
  visible: boolean
  required: boolean
  editable: boolean
  defaultValue?: string
  allowedRoles: string[]
  validationPattern?: string
  validationMessage?: string
}

export interface WorkflowStageBehavior {
  workflowInstanceId: string
  nodeId: string
  stageKey: string
  stageName: string
  fieldPolicies: WorkflowStageFieldPolicy[]
}

export interface DocumentContentCursor {
  ordinal: number
  contentItemId: string
}

export interface DocumentContentItem {
  contentItemId: string
  documentId: string
  contentItemVersionId: string
  documentVersionId: string
  artifactId: string
  name: string
  mediaType: string
  sizeBytes: number
  plaintextSha256: string
  ordinal: number
  status: string
  versionNumber: number
  createdAt: string
  updatedAt: string
}

export interface DocumentContentItemPage {
  items: DocumentContentItem[]
  total: number
  nextCursor?: DocumentContentCursor
  take: number
}

export interface ArchiveEntrySummary {
  index: number
  name: string
  path: string
  isDirectory: boolean
  sizeBytes: number
  compressedSizeBytes: number
  hasSafePath: boolean
}

export interface ArchiveEntryPage {
  items: ArchiveEntrySummary[]
  total: number
  skip: number
  take: number
}

export interface DocumentVersionHistoryItem {
  versionId: string
  versionNumber: number
  revisionNumber: number
  state: string
  comment?: string
  createdBy: string
  createdAt: string
  isCurrent: boolean
  contentItemCount: number
  sizeBytes: number
}

export interface DocumentVersionHistoryPage {
  items: DocumentVersionHistoryItem[]
  total: number
  skip: number
  take: number
}

export interface DocumentContentItemVersionHistoryItem {
  contentItemVersionId: string
  documentVersionId: string
  artifactId: string
  versionNumber: number
  name: string
  mediaType: string
  sizeBytes: number
  plaintextSha256: string
  comment?: string
  createdBy: string
  createdAt: string
  isCurrent: boolean
}

export interface DocumentContentItemVersionHistoryPage {
  items: DocumentContentItemVersionHistoryItem[]
  total: number
  skip: number
  take: number
}

export interface ViewerRouteDecision {
  allowed: boolean
  provider?: string
  operation: string
  reasonCode: string
  failureReason?: string
}

export interface DocumentCapabilityAction {
  allowed: boolean
  reasonCode?: string
}

export interface DocumentCapabilityActions {
  store: DocumentCapabilityAction
  preview: DocumentCapabilityAction
  edit: DocumentCapabilityAction
  annotate: DocumentCapabilityAction
  redact: DocumentCapabilityAction
  split: DocumentCapabilityAction
  merge: DocumentCapabilityAction
  print: DocumentCapabilityAction
  export: DocumentCapabilityAction
  compare: DocumentCapabilityAction
  sign: DocumentCapabilityAction
  index: DocumentCapabilityAction
  thumbnail: DocumentCapabilityAction
  download: DocumentCapabilityAction
  createVersion: DocumentCapabilityAction
}

export interface DocumentCapabilityDecision {
  formatCode: string
  displayName: string
  handler: string
  extension: string
  mediaType: string
  requiresServerPreparation: boolean
  policyScope: 'Platform' | 'Tenant' | 'Room'
  maxSizeBytes?: number
  actions: DocumentCapabilityActions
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

export interface DirectorySyncPolicyRecord {
  tenantId: string
  providerId: string
  providerName: string
  isEnabled: boolean
  missingUserAction: 'Keep' | 'Suspend'
  gracePeriodDays: number
  reactivateWhenFound: boolean
  releaseNamedSeat: boolean
  version: number
  lastSyncAt?: string
  lastSyncStatus?: 'Succeeded' | 'Failed'
  lastUserCount: number
  lastGroupCount: number
  updatedBy: string
}

export interface DirectorySyncRunRecord {
  runId: string
  tenantId: string
  providerId: string
  source: string
  status: 'Succeeded' | 'Failed'
  isComplete: boolean
  receivedUsers: number
  createdUsers: number
  updatedUsers: number
  suspendedUsers: number
  reactivatedUsers: number
  groupMemberships: number
  failureReason?: string
  startedAt: string
  completedAt: string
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

export interface RepositoryPermissionDefinition {
  permissionCode: string
  displayName: string
  description?: string
  category: string
}

export interface RepositoryRoleRecord {
  repositoryRoleId: string
  tenantId?: string
  roleCode: string
  displayName: string
  description?: string
  isSystem: boolean
  isActive: boolean
  version: number
  permissions: string[]
}

export interface RepositoryGroupRecord {
  groupId: string
  tenantId: string
  groupCode: string
  displayName: string
  description?: string
  source: 'System' | 'Native' | 'External'
  providerId?: string
  externalGroupId?: string
  isActive: boolean
  version: number
  memberUserIds: string[]
}

export interface RepositoryPrincipalRecord {
  subjectType: 'User' | 'Group'
  subjectId: string
  displayName: string
  detail?: string
  source: string
}

export interface RepositoryAccessAssignmentRecord {
  assignmentId: string
  subjectType: 'User' | 'Group'
  subjectId: string
  subjectName: string
  repositoryRoleId?: string
  roleCode?: string
  roleName?: string
  effect: 'Allow' | 'NoAccess'
}

export interface RepositoryAccessResolution {
  roomId: string
  folderId?: string
  resourceName: string
  hasLocalOverride: boolean
  accessMode: 'Inherit' | 'Restricted'
  sourceType: 'Room' | 'Folder'
  sourceId: string
  sourceName: string
  localVersion: number
  canManage: boolean
  assignments: RepositoryAccessAssignmentRecord[]
}

export interface RepositoryRoomAccessOverview {
  roomId: string
  roomCode: string
  displayName: string
  description?: string
  isConfigured: boolean
  groupAssignmentCount: number
  userExceptionCount: number
  assignmentCount: number
  restrictedFolderCount: number
}

export interface RepositoryAuthorizationReadiness {
  isReady: boolean
  cutoverMigrationApplied: boolean
  legacyGrantArchiveAvailable: boolean
  unconfiguredRoomCount: number
  emptyRestrictedScopeCount: number
  restrictedScopeWithoutBrowseCount: number
  restrictedScopeWithoutManagerCount: number
  pendingLegacyDocumentGrantReviewCount: number
  checkedAt: string
  blockers: string[]
}

export interface RepositoryEffectivePermissions {
  roomId: string
  folderId?: string
  permissions: string[]
  canManageAccess: boolean
}

export interface RepositoryPermissionEvaluation {
  permissionCode: string
  displayName: string
  category: string
  allowed: boolean
  reasonCode: string
  reason: string
  matchedAssignments: string[]
  trace?: RepositoryPermissionTraceStep[]
}

export interface RepositoryPermissionTraceStep {
  stage: string
  result: string
  summary: string
  evidence: string[]
}

export interface RepositoryUserAccessReport {
  userId: string
  userDisplayName: string
  userEmail: string
  userActive: boolean
  roomId: string
  folderId?: string
  resourceName: string
  sourceType: 'Room' | 'Folder'
  sourceId: string
  sourceName: string
  hasSecurityScope: boolean
  repositoryGroups: string[]
  externalGroups: string[]
  externalGroupsObservedAt?: string
  accessProfiles: string[]
  productPermissions: string[]
  permissions: RepositoryPermissionEvaluation[]
  generatedAt: string
}

export interface RepositoryAccessSimulationResult {
  current: RepositoryUserAccessReport
  simulatedPermissions: RepositoryPermissionEvaluation[]
  scenario: string
  allowedBefore: number
  allowedAfter: number
  newlyAllowed: string[]
  newlyDenied: string[]
  isPersisted: boolean
  generatedAt: string
}

export interface RepositoryPermissionAuditRecord {
  auditEventId: string
  userId?: string
  actorDisplayName: string
  action: string
  entityType: string
  entityId?: string
  succeeded: boolean
  failureReason?: string
  metadata: Record<string, string>
  occurredAt: string
}

export interface RepositoryPermissionAuditPage {
  items: RepositoryPermissionAuditRecord[]
  total: number
  skip: number
  take: number
}

export interface RepositoryAccessRequestRecord {
  requestId: string
  requesterUserId: string
  requesterName: string
  roomId: string
  folderId?: string
  resourceName: string
  repositoryRoleId: string
  roleName: string
  justification: string
  status: 'Pending' | 'Approved' | 'Rejected' | 'Cancelled'
  requestedAt: string
  desiredExpiresAt?: string
  decidedByName?: string
  decidedAt?: string
  decisionNote?: string
  accessExpiresAt?: string
  requiredApprovalSteps: number
  completedApprovalSteps: number
  firstApproverName?: string
  firstApprovedAt?: string
}

export interface RepositoryAccessGrantReviewRecord {
  grantId: string
  requestId: string
  userId: string
  userName: string
  roomId: string
  folderId?: string
  resourceName: string
  repositoryRoleId: string
  roleName: string
  grantedAt: string
  expiresAt: string
  reviewDueAt: string
  status: 'Active' | 'Expired' | 'Revoked'
}

export interface RepositoryAccessGovernancePolicy {
  tenantId: string
  defaultMaximumDurationDays: number
  roleMaximumDurationDays: Record<string, number>
  sensitiveRoleCodes: string[]
  requireDecisionNote: boolean
  reviewIntervalDays: number
  reminderDays: number
  escalationDays: number
  notifyAdministrators: boolean
  reviewerUserIds: string[]
  version: number
}

export interface RepositoryAccessCertificationCampaign {
  campaignId: string
  tenantId: string
  name: string
  roomId: string
  folderId?: string
  resourceName: string
  startsAt: string
  dueAt: string
  status: 'Scheduled' | 'Active' | 'Overdue' | 'Completed' | 'Cancelled'
  totalItems: number
  pendingItems: number
  attestedItems: number
  extendedItems: number
  revokedItems: number
  completedAt?: string
  version: number
  templateId?: string
  generatedFor?: string
  reviewerUserIds: string[]
  cancelledAt?: string
  cancellationNote?: string
}

export interface RepositoryAccessCertificationTemplate {
  templateId: string
  tenantId: string
  name: string
  roomId: string
  folderId?: string
  resourceName: string
  intervalMonths: 1 | 3 | 6 | 12
  reviewWindowDays: number
  nextRunAt: string
  lastGeneratedAt?: string
  isActive: boolean
  version: number
}

export interface RepositoryAccessCertificationItem {
  certificationItemId: string
  campaignId: string
  itemType: 'PermanentAssignment' | 'TemporaryGrant'
  sourceId: string
  subjectType: 'User' | 'Group'
  subjectId: string
  subjectName: string
  roleName: string
  sourceResourceName: string
  accessExpiresAt?: string
  decision: 'Pending' | 'Attested' | 'Extended' | 'Revoked'
  decidedByName?: string
  decidedAt?: string
  decisionNote?: string
}

export interface RepositoryAccessRiskFinding {
  findingId: string
  tenantId: string
  category: 'InactiveAccount' | 'DormantAccount' | 'PrivilegedAccess' | 'SensitiveRole' | 'DirectAssignment' | 'ConflictingRules' | 'OverdueTemporaryAccess'
  severity: 'Critical' | 'High' | 'Medium' | 'Low'
  status: 'Open' | 'Acknowledged' | 'Resolved'
  title: string
  description: string
  recommendation: string
  subjectType?: 'User' | 'Group'
  subjectId?: string
  subjectName?: string
  roleName?: string
  roomId?: string
  folderId?: string
  resourceName?: string
  sourceType: string
  sourceId: string
  evidence: Record<string, string>
  firstDetectedAt: string
  lastDetectedAt: string
  acknowledgedBy?: string
  acknowledgedAt?: string
  resolvedAt?: string
  version: number
  remediationAction?: 'Revoke' | 'MoveToGroup' | 'StartCertification'
  remediatedBy?: string
  remediatedAt?: string
}

export interface RepositoryAccessRiskScanResult {
  tenantId: string
  detectedCount: number
  openCount: number
  acknowledgedCount: number
  resolvedCount: number
  scannedAt: string
}

export interface RepositoryApprovalAssignment {
  assignmentId: string
  subjectType: 'User' | 'Group'
  subjectId: string
  subjectName: string
  source: string
}

export interface RepositoryApprovalDelegationResolution {
  roomId: string
  folderId?: string
  resourceName: string
  hasLocalOverride: boolean
  sourceType?: 'Room' | 'Folder'
  sourceId?: string
  sourceName?: string
  localVersion: number
  requireSecondApproval: boolean
  assignments: RepositoryApprovalAssignment[]
}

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

export type IntegrationAvailability = 'Available' | 'InBuild' | 'Planned'
export type IntegrationConnectionStatus = 'Draft' | 'Active' | 'Disabled' | 'NeedsAttention'
export type IntegrationAuthenticationMode = 'None' | 'OAuth2' | 'ServiceAccount' | 'ApiKey' | 'WebhookSecret'

export interface IntegrationProviderDescriptor {
  providerCode: string
  displayName: string
  category: string
  description: string
  availability: IntegrationAvailability
  preferredAuthenticationMode: IntegrationAuthenticationMode
  existingRoute?: string
  capabilities: string[]
}

export interface IntegrationConnection {
  connectionId: string
  tenantId: string
  providerCode: string
  displayName: string
  status: IntegrationConnectionStatus
  authenticationMode: IntegrationAuthenticationMode
  endpointUri?: string
  secretReference?: string
  settings: Record<string, unknown>
  lastTestedAt?: string
  lastSucceededAt?: string
  lastError?: string
  nextRunAt?: string
  lastRunAt?: string
  failureCount: number
  continuationCursor?: string
  leaseExpiresAt?: string
  lastExecutionId?: string
  version: number
  createdBy: string
  updatedBy: string
  createdAt: string
  updatedAt: string
}

export type MarketplacePackCategory =
  | 'GeneralBusiness'
  | 'Insurance'
  | 'Transportation'
  | 'Finance'
  | 'HumanResources'
  | 'Legal'
  | 'Healthcare'

export type MarketplaceInstallationStatus =
  | 'SetupRequired'
  | 'Ready'
  | 'Active'
  | 'UpdateAvailable'
  | 'Archived'

export interface MarketplacePackSummary {
  packCode: string
  version: string
  name: string
  description: string
  publisher: string
  category: MarketplacePackCategory
  minimumPlatformVersion: string
  manifestSha256: string
  workflowTemplateCount: number
  documentTypeTemplateCount: number
  notificationTemplateCount: number
  requiredConnectionCount: number
  installed: boolean
  installationStatus?: MarketplaceInstallationStatus
  installedVersion?: string
}

export interface MarketplaceConnectionSlot {
  slotKey: string
  name: string
  description: string
  required: boolean
  requiredOperations: string[]
  requiredOutputMappings?: MarketplaceConnectionOutputRequirement[]
}

export interface MarketplaceConnectionOutputRequirement {
  operationKey: string
  targetFieldKey: string
  description: string
  requiredBinding?: MarketplaceOutputBindingRequirement
}

export interface MarketplaceConnectionCompatibility {
  slotKey: string
  connectionId: string
  displayName: string
  providerCode: string
  compatible: boolean
  issues: string[]
  syntheticDataOnly: boolean
}

export interface MarketplaceOutputBindingRequirement {
  bindingKind: 'Direct' | 'Reduction'
  sourcePath: string
  valuePath?: string
  reductionOperator?: string
  emptyValueJson?: string
}

export interface MarketplaceRoleSlot {
  slotKey: string
  name: string
  description: string
  required: boolean
}

export interface MarketplaceAssignmentSlot {
  slotKey: string
  name: string
  description: string
  required: boolean
  recommendedCompletionRule: string
}

export type MarketplaceResourceKind = 'GenerationTemplate'

export interface MarketplaceResourceSlot {
  slotKey: string
  name: string
  description: string
  required: boolean
  resourceKind: MarketplaceResourceKind
}

export interface MarketplaceResourceCandidate {
  resourceId: string
  name: string
  description?: string
  kind: MarketplaceResourceKind
}

export interface MarketplaceDocumentFieldTemplate {
  fieldKey: string
  label: string
  fieldType: DocumentMetadataFieldType
  isRequired: boolean
  isSearchable: boolean
  isSensitive: boolean
  options: string[]
  helpText?: string
}

export interface MarketplaceDocumentTypeTemplate {
  templateKey: string
  typeCode: string
  name: string
  description: string
  iconKey: string
  allowMultipleFiles: boolean
  fields: MarketplaceDocumentFieldTemplate[]
}

export interface MarketplaceWorkflowTemplate {
  templateKey: string
  name: string
  description: string
  suggestedWorkflowCode: string
  documentTypeTemplateKey: string
  graph: WorkflowGraphDefinition
}

export interface MarketplaceNotificationTemplate {
  templateKey: string
  name: string
  subjectTemplate: string
  bodyTemplate: string
  bodyFormat: 'PlainText' | 'Html'
}

export interface MarketplacePackDefinition {
  packCode: string
  version: string
  name: string
  description: string
  publisher: string
  category: MarketplacePackCategory
  minimumPlatformVersion: string
  manifestSha256: string
  documentTypes: MarketplaceDocumentTypeTemplate[]
  workflowTemplates: MarketplaceWorkflowTemplate[]
  connectionSlots: MarketplaceConnectionSlot[]
  roleSlots: MarketplaceRoleSlot[]
  assignmentSlots: MarketplaceAssignmentSlot[]
  resourceSlots: MarketplaceResourceSlot[]
  notificationTemplates: MarketplaceNotificationTemplate[]
}

export type MarketplaceSetupStepKind = 'Review' | 'DocumentTypes' | 'FormsAndTemplates' |
  'PeopleAndGroups' | 'ConnectionsAndAdapters' | 'NotificationsAndReminders' |
  'WorkflowVariations' | 'WorkflowPreview' | 'Finish'

export type MarketplaceSetupStepStatus = 'Complete' | 'Current' | 'Blocked' | 'Ready' | 'Optional'

export interface MarketplaceSetupStep {
  stepKey: string
  kind: MarketplaceSetupStepKind
  position: number
  title: string
  why: string
  whatWillHappen: string
  required: boolean
  status: MarketplaceSetupStepStatus
  issues: string[]
  customerAction: string
  performedAutomatically: boolean
  includes: string[]
}

export interface MarketplacePackSetupPreview {
  packCode: string
  packVersion: string
  packName: string
  steps: MarketplaceSetupStep[]
}

export interface MarketplaceSetupPlan {
  installationId: string
  packCode: string
  packVersion: string
  currentStep: number
  totalSteps: number
  readyToFinish: boolean
  steps: MarketplaceSetupStep[]
}

export interface MarketplacePackInstallation {
  installationId: string
  tenantId: string
  packCode: string
  installedVersion: string
  status: MarketplaceInstallationStatus
  rowVersion: number
  installedBy: string
  installedAt: string
  updatedBy: string
  updatedAt: string
  connectionBindings: Record<string, string>
  roleBindings: Record<string, string>
  resourceBindings: Record<string, string>
}

export interface MarketplaceInstalledWorkflow {
  tenantId: string
  workflowId: string
  installationId: string
  packCode: string
  packVersion: string
  templateKey: string
  sourceSha256: string
  customized: boolean
}

export interface MarketplaceInstalledDocumentType {
  tenantId: string
  documentTypeId: string
  installationId: string
  packCode: string
  packVersion: string
  templateKey: string
  sourceSha256: string
  customized: boolean
}

export interface MarketplaceInstalledNotificationTemplate {
  tenantId: string
  notificationTemplateId: string
  installationId: string
  packCode: string
  packVersion: string
  templateKey: string
  sourceSha256: string
  customized: boolean
}

export interface MarketplacePackDetail {
  pack: MarketplacePackDefinition
  installation?: MarketplacePackInstallation
}

export interface MarketplaceInstallationDetail {
  installation: MarketplacePackInstallation
  pack: MarketplacePackDefinition
  latestPack: MarketplacePackDefinition
  updateAvailable: boolean
  workflows: MarketplaceInstalledWorkflow[]
  documentTypes: MarketplaceInstalledDocumentType[]
  notificationTemplates: MarketplaceInstalledNotificationTemplate[]
}

export interface MarketplacePackUpdatePreview {
  installationId: string
  packCode: string
  installedVersion: string
  targetVersion: string
  targetManifestSha256: string
  updateAvailable: boolean
  addedWorkflowTemplates: string[]
  changedWorkflowTemplates: string[]
  removedWorkflowTemplates: string[]
  addedDocumentTypeTemplates: string[]
  changedDocumentTypeTemplates: string[]
  removedDocumentTypeTemplates: string[]
  addedNotificationTemplates: string[]
  changedNotificationTemplates: string[]
  removedNotificationTemplates: string[]
  preservedWorkflowCount: number
  preservedDocumentTypeCount: number
  preservedNotificationTemplateCount: number
  requiresConfiguration: boolean
}

export type InsuranceConnectorRiskClass = 'ReadOnly' | 'ReversibleWrite' | 'GovernedBusinessUpdate' | 'IrreversibleFinancialAction'
export type InsuranceConnectorCertificationStatus = 'Draft' | 'Certified' | 'Active' | 'Suspended' | 'Revoked' | 'Expired'
export type InsuranceConnectorConformanceSessionStatus = 'Pending' | 'Running' | 'Succeeded' | 'Failed' | 'Cancelled' | 'NeedsAttention'

export interface InsuranceConnectorOperationDescriptor {
  operationCode: string
  contractVersion: string
  riskClass: InsuranceConnectorRiskClass
  requiresIdempotencyKey: boolean
  requiresBusinessApproval: boolean
  requestSchema: string
  responseSchema: string
}

export interface InsuranceConnectorContractDescriptor {
  contractVersion: string
  conformanceSuiteVersion: string
  schemaCatalog: string
  operations: InsuranceConnectorOperationDescriptor[]
  requiredCoreOperations: string[]
}

export interface InsuranceConnectorAdapter {
  adapterId: string
  tenantId: string
  connectionId: string
  adapterCode: string
  adapterVersion: string
  contractVersion: string
  customerSystemProfile: string
  connectorSubject?: string
  status: InsuranceConnectorCertificationStatus
  supportedOperations: string[]
  certifiedOperations: string[]
  conformanceSuiteVersion?: string
  evidenceSha256?: string
  evidenceSigningKeyId?: string
  certifiedBy?: string
  certifiedAt?: string
  certificationExpiresAt?: string
  certifiedConnectionVersion?: number
  financialActionsEnabled: boolean
  businessApprovalReference?: string
  activatedBy?: string
  activatedAt?: string
  version: number
  createdBy: string
  updatedBy: string
  createdAt: string
  updatedAt: string
}

export interface InsuranceConnectorCertificationEvent {
  eventId: string
  tenantId: string
  adapterId: string
  connectionId: string
  eventType: 'DraftSaved' | 'Certified' | 'Activated' | 'Suspended' | 'Revoked'
  adapterCode: string
  adapterVersion: string
  contractVersion: string
  customerSystemProfile: string
  conformanceSuiteVersion?: string
  operationCodes: string[]
  evidenceSha256?: string
  evidenceSigningKeyId?: string
  certificationExpiresAt?: string
  certifiedConnectionVersion?: number
  financialActionsEnabled: boolean
  businessApprovalReference?: string
  reason?: string
  actorUserId: string
  occurredAt: string
}

export interface InsuranceConnectorComplianceAssessment {
  adapterId: string
  connectionId: string
  adapterCode: string
  adapterVersion: string
  customerSystemProfile: string
  persistedStatus: InsuranceConnectorAdapter['status']
  complianceState: 'Eligible' | 'Expiring' | 'Inactive' | 'CertificationMissing' | 'ConnectorIdentityUnbound' | 'Expired' | 'ConfigurationChanged' | 'ContractOutdated' | 'EvidenceInvalid' | 'OperationCoverageIncomplete'
  runtimeEligible: boolean
  supportsFinancialActions: boolean
  financialActionsEligible: boolean
  issueCodes: string[]
  contractVersion: string
  conformanceSuiteVersion: string | null
  certifiedOperations: string[]
  certificationExpiresAt: string | null
  certifiedConnectionVersion: number | null
  currentConnectionVersion: number | null
  assessedAt: string
}

export interface InsuranceConnectorConformanceScenario {
  operationCode: string
  schemaValid: boolean
  idempotencyVerified: boolean
  sensitiveOutputAbsent: boolean
  passed: boolean
  failureCode?: string
}

export interface InsuranceConnectorConformanceEvidence {
  adapterId: string
  adapterCode: string
  adapterVersion: string
  customerSystemProfile: string
  connectorSubject: string
  connectionVersion?: number
  contractVersion: string
  conformanceSuiteVersion: string
  passedOperations: string[]
  scenarios: InsuranceConnectorConformanceScenario[]
  issuedAt: string
  expiresAt: string
}

export interface InsuranceConnectorConformanceAttestation {
  evidence: InsuranceConnectorConformanceEvidence
  evidenceSha256: string
  signingKeyId: string
}

export interface InsuranceConnectorConformanceSession {
  sessionId: string
  tenantId: string
  adapterId: string
  connectionId: string
  connectionVersion: number
  adapterCode: string
  adapterVersion: string
  customerSystemProfile: string
  connectorSubject: string
  contractVersion: string
  conformanceSuiteVersion: string
  status: InsuranceConnectorConformanceSessionStatus
  totalJobs: number
  succeededJobs: number
  failedJobs: number
  attestation?: InsuranceConnectorConformanceAttestation
  failureCode?: string
  version: number
  createdBy: string
  createdAt: string
  updatedAt: string
  completedAt?: string
}

export interface InsuranceConnectorConformanceEvent {
  eventId: string
  sessionId: string
  entityType: string
  entityId: string
  operationCode?: string
  previousStatus?: string
  currentStatus: string
  attempt?: number
  actorUserId: string
  occurredAt: string
}

export interface SecretReferenceRecord {
  secretReference: string
  provider: string
  locator: string
}

export type UserNotificationSeverity = 'Info' | 'Attention' | 'Urgent'
export type UserNotificationView = 'All' | 'Unread' | 'ActionRequired'

export interface UserNotification {
  notificationId: string
  eventType: string
  entityType: string
  entityId: string
  roomId?: string
  severity: UserNotificationSeverity
  title: string
  message: string
  actionUrl: string
  requiresAction: boolean
  readAt?: string
  resolvedAt?: string
  createdAt: string
}

export interface UserNotificationPage {
  items: UserNotification[]
  totalCount: number
  unreadCount: number
  actionRequiredCount: number
  nextCursor?: string
}

export interface NotificationDeliveryHealth {
  generatedLast24Hours: number
  unreadInApp: number
  actionRequiredInApp: number
  queuedEmails: number
  processingEmails: number
  retryScheduledEmails: number
  deadLetteredEmails: number
  deliveredLast24Hours: number
  oldestPendingEmailAt?: string
  lastDeliveredEmailAt?: string
  lastFailedEmailAt?: string
  lastFailureCode?: string
}
