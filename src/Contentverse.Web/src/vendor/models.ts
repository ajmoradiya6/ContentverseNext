export type VendorCustomerHealth = 'Healthy' | 'Attention' | 'Critical'

export interface VendorCustomerSummary {
  tenantId: string
  displayName: string
  tenantStatus: string
  planCode?: string
  planName?: string
  subscriptionStatus: string
  purchasedSeats: number
  assignedSeats: number
  pendingSeats: number
  activeUsers30Days: number
  roomCount: number
  documentCount: number
  storageBytes: number
  operationalIssueCount: number
  health: VendorCustomerHealth
  createdAt: string
  lastActivityAt: string
}

export interface VendorDashboard {
  totals: {
    totalCustomers: number
    activeCustomers: number
    trialingCustomers: number
    pastDueCustomers: number
    criticalCustomers: number
    customersRequiringAttention: number
    purchasedSeats: number
    assignedSeats: number
    activeUsers30Days: number
    documentCount: number
    storageBytes: number
    operationalIssueCount: number
  }
  requiringAttention: VendorCustomerSummary[]
  recentlyActive: VendorCustomerSummary[]
  generatedAt: string
}

export interface VendorCustomerPage {
  items: VendorCustomerSummary[]
  totalCount: number
  page: number
  pageSize: number
}

export interface VendorCustomerDetail {
  customer: VendorCustomerSummary
  features: {
    featureCode: string
    displayName: string
    entitled: boolean
    activityCount30Days: number
    activityCountPrevious30Days: number
    trendPercent: number
    lastUsedAt?: string
  }[]
  adoption: {
    entitledFeatures: number
    activeFeatures30Days: number
    unusedFeatures30Days: number
    adoptionPercent: number
    activityCount30Days: number
    activityCountPrevious30Days: number
    trendPercent: number
  }
  operations: {
    failedDocumentJobs: number
    failedWorkflows: number
    captureExceptions: number
    integrationExceptions: number
    oldestOutstandingAt?: string
  }
  currentPeriodStartsAt?: string
  currentPeriodEndsAt?: string
  externalCustomerId?: string
  externalSubscriptionId?: string
  cancelAtPeriodEnd: boolean
}

export interface VendorPlatformHealth {
  healthyCustomers: number
  attentionCustomers: number
  criticalCustomers: number
  failedDocumentJobs: number
  failedWorkflows: number
  captureExceptions: number
  integrationExceptions: number
  oldestOutstandingAt?: string
  affectedCustomers: VendorCustomerSummary[]
  generatedAt: string
}

export interface VendorAccess {
  vendorUserId: string
  subject: string
  displayName: string
  role: VendorUserRole
  permissions: string[]
  groups: string[]
  roles: string[]
}

export type VendorUserRole = 'Administrator' | 'Support' | 'Viewer'
export type VendorUserStatus = 'Active' | 'Suspended'

export interface VendorUser {
  vendorUserId: string
  providerId: string
  providerSubject?: string
  email: string
  displayName: string
  role: VendorUserRole
  status: VendorUserStatus
  version: number
  lastSignedInAt?: string
  createdBy: string
  updatedBy: string
  createdAt: string
  updatedAt: string
}


export type VendorServiceStatus = 'Healthy' | 'Degraded' | 'Down' | 'Unknown' | 'Stopped'

export interface VendorServiceHealthSnapshot {
  overallStatus: VendorServiceStatus
  healthyServices: number
  degradedServices: number
  downServices: number
  unknownServices: number
  services: {
    serviceKey: string
    displayName: string
    category: string
    status: VendorServiceStatus
    activeInstances: number
    knownInstances: number
    versions: string[]
    lastHeartbeatAt?: string
    oldestActiveStartedAt?: string
    detail: string
  }[]
  queues: {
    queueKey: string
    displayName: string
    status: VendorServiceStatus
    pendingCount: number
    processingCount: number
    failedCount: number
    oldestPendingAt?: string
  }[]
  dependencies: {
    dependencyKey: string
    displayName: string
    status: VendorServiceStatus
    responseMilliseconds?: number
    detail: string
    checkedAt: string
  }[]
  generatedAt: string
}


export type VendorIncidentSeverity = 'Information' | 'Warning' | 'High' | 'Critical'
export type VendorIncidentStatus = 'Open' | 'Resolved'
export type VendorIncidentSourceType = 'Service' | 'Dependency' | 'Queue'

export interface VendorIncidentSummary {
  incidentId: string
  sourceType: VendorIncidentSourceType
  sourceKey: string
  displayName: string
  title: string
  detail: string
  severity: VendorIncidentSeverity
  status: VendorIncidentStatus
  affectedCustomerCount: number
  openedAt: string
  lastObservedAt: string
  resolvedAt?: string
}

export interface VendorIncidentPage {
  items: VendorIncidentSummary[]
  page: number
  pageSize: number
  total: number
  openCount: number
  criticalCount: number
  highCount: number
  resolvedLast30Days: number
  uptime: { day: string; availabilityPercent: number; healthySamples: number; totalSamples: number; incidentCount: number }[]
}

export interface VendorIncidentDetail {
  incident: VendorIncidentSummary
  affectedCustomers: { tenantId: string; displayName: string }[]
  timeline: { eventId: string; kind: 'Opened' | 'SeverityChanged' | 'RecoveryObserved' | 'AutoResolved'; severity: VendorIncidentSeverity; detail: string; occurredAt: string }[]
}

export interface VendorMaintenanceWindow {
  maintenanceWindowId: string
  name: string
  reason: string
  sourceType?: VendorIncidentSourceType
  sourceKey?: string
  startsAt: string
  endsAt: string
  createdBy: string
  createdAt: string
  cancelledAt?: string
  cancelledBy?: string
}

export interface VendorFeatureUsageSummary {
  featureCode: string
  displayName: string
  description?: string
  entitledCustomers: number
  activeCustomers30Days: number
  activeCustomersPrevious30Days: number
  activityCount30Days: number
  activityCountPrevious30Days: number
  adoptionPercent: number
  trendPercent: number
  lastUsedAt?: string
}

export interface VendorFeatureUsageDashboard {
  totals: {
    totalFeatures: number
    entitledFeatureAssignments: number
    activeFeatureAssignments30Days: number
    unusedFeatureAssignments30Days: number
    overallAdoptionPercent: number
    activeCustomers30Days: number
  }
  features: VendorFeatureUsageSummary[]
  trend: { day: string; activityCount: number; activeCustomers: number }[]
  generatedAt: string
}

export type VendorFeatureCustomerUsageStatus = 'Active' | 'Unused' | 'Declining'

export interface VendorFeatureCustomerPage {
  feature: VendorFeatureUsageSummary
  customers: {
    tenantId: string
    displayName: string
    planCode?: string
    planName?: string
    purchasedSeats: number
    assignedSeats: number
    activeUsers30Days: number
    activityCount30Days: number
    activityCountPrevious30Days: number
    trendPercent: number
    lastUsedAt?: string
    usageStatus: VendorFeatureCustomerUsageStatus
  }[]
  total: number
  page: number
  pageSize: number
}

export type VendorCustomerRiskLevel = 'Healthy' | 'Attention' | 'Critical'
export type VendorCustomerRiskCategory = 'Subscription' | 'Engagement' | 'Adoption' | 'Capacity' | 'Operations'

export interface VendorCustomerRiskPage {
  totals: {
    totalCustomers: number
    healthyCustomers: number
    attentionCustomers: number
    criticalCustomers: number
    inactiveCustomers: number
    lowAdoptionCustomers: number
    capacityPressureCustomers: number
    trialsExpiringCustomers: number
    averageRiskScore: number
  }
  items: {
    tenantId: string
    displayName: string
    planCode?: string
    planName?: string
    subscriptionStatus: string
    riskScore: number
    riskLevel: VendorCustomerRiskLevel
    reasons: { code: string; category: VendorCustomerRiskCategory; points: number; message: string }[]
    purchasedSeats: number
    assignedSeats: number
    activeUsers30Days: number
    entitledFeatures: number
    activeFeatures30Days: number
    adoptionPercent: number
    activityTrendPercent: number
    operationalIssueCount: number
    incidentCount30Days: number
    lastActivityAt: string
    currentPeriodEndsAt?: string
  }[]
  trend: { day: string; healthyCustomers: number; attentionCustomers: number; criticalCustomers: number; averageRiskScore: number }[]
  plans: { planCode: string; displayName: string }[]
  total: number
  page: number
  pageSize: number
  generatedAt: string
}

export type VendorRevenueCustomerState = 'Active' | 'Trialing' | 'PastDue' | 'Cancelling' | 'Suspended' | 'Cancelled' | 'Unpriced'

export interface VendorRevenuePage {
  totals: { currency: string; projectedMrrMinor: number; projectedArrMinor: number; revenueAtRiskMrrMinor: number; activeSubscriptions: number; trialingSubscriptions: number; pastDueSubscriptions: number; cancellingSubscriptions: number; unpricedSubscriptions: number; purchasedSeats: number }
  currencies: { currency: string; customerCount: number; projectedMrrMinor: number; projectedArrMinor: number }[]
  plans: { planCode: string; displayName: string; customerCount: number; purchasedSeats: number; projectedMrrMinor: number; revenueSharePercent: number }[]
  trend: { day: string; projectedMrrMinor: number; revenueAtRiskMrrMinor: number; activeSubscriptions: number; trialingSubscriptions: number }[]
  customers: {
    tenantId: string
    displayName: string
    planCode: string
    planName: string
    subscriptionStatus: string
    state: VendorRevenueCustomerState
    purchasedSeats: number
    assignedSeats: number
    currency?: string
    unitAmountMinor?: number
    billingInterval?: string
    projectedMrrMinor?: number
    currentPeriodStartsAt: string
    currentPeriodEndsAt?: string
    cancelAtPeriodEnd: boolean
    externalCustomerId?: string
    externalSubscriptionId?: string
  }[]
  total: number
  page: number
  pageSize: number
  generatedAt: string
}

export type VendorForecastConfidence = 'Low' | 'Medium' | 'High'
export type VendorCapacityUrgency = 'Immediate' | 'Within30Days' | 'Within60Days' | 'Within90Days' | 'Monitor'
export type VendorExpansionOpportunityType = 'SeatExpansion' | 'GrowthReview' | 'StorageGrowth' | 'Underutilized' | 'Monitor'
export interface VendorCapacityForecastPage {
  totals: { totalCustomers: number; immediateOpportunities: number; opportunitiesWithin90Days: number; underutilizedCustomers: number; purchasedSeats: number; assignedSeats: number; documentCount: number; storageBytes: number; projectedAssignedSeats30Days: number; projectedAssignedSeats60Days: number; projectedAssignedSeats90Days: number; projectedDocuments30Days: number; projectedDocuments60Days: number; projectedDocuments90Days: number; projectedStorageBytes30Days: number; projectedStorageBytes60Days: number; projectedStorageBytes90Days: number }
  customers: { tenantId: string; displayName: string; planCode?: string; planName?: string; purchasedSeats: number; assignedSeats: number; seatUtilizationPercent: number; netSeatGrowth30Days: number; estimatedSeatCapacityDays?: number; documentCount: number; documentsAdded30Days: number; storageBytes: number; storageAdded30Days: number; projectedAssignedSeats30Days: number; projectedAssignedSeats60Days: number; projectedAssignedSeats90Days: number; projectedDocuments90Days: number; projectedStorageBytes90Days: number; opportunityType: VendorExpansionOpportunityType; urgency: VendorCapacityUrgency; confidence: VendorForecastConfidence; opportunityScore: number; reasons: { code: string; message: string }[] }[]
  plans: { planCode: string; displayName: string }[]
  total: number
  page: number
  pageSize: number
  generatedAt: string
}

export type VendorAlertConditionType = 'CustomerRiskScore' | 'InactivityDays' | 'AdoptionBelowPercent' | 'UsageDeclinePercent' | 'SubscriptionPastDue' | 'CancellationScheduled' | 'TrialExpiringDays' | 'SeatUtilizationPercent' | 'SeatCapacityDays' | 'StorageGrowthBytes' | 'OpenIncident'
export type VendorAlertScopeType = 'Estate' | 'Plan' | 'Customer'
export type VendorAlertChannel = 'InApp' | 'Email' | 'InAppAndEmail'
export type VendorAlertFrequency = 'Immediate' | 'Daily' | 'Weekly'

export interface VendorAlertRule {
  ruleId: string
  name: string
  conditionType: VendorAlertConditionType
  threshold?: number
  scopeType: VendorAlertScopeType
  scopeValue?: string
  channel: VendorAlertChannel
  frequency: VendorAlertFrequency
  cooldownMinutes: number
  enabled: boolean
  version: number
  createdBy: string
  updatedBy: string
  createdAt: string
  updatedAt: string
}

export interface VendorAlertDashboard {
  rules: VendorAlertRule[]
  alerts: {
    alertId: string
    ruleId: string
    ruleName: string
    fingerprint: string
    tenantId?: string
    title: string
    detail: string
    severity: string
    status: 'Active' | 'Recovered'
    triggeredAt: string
    lastObservedAt: string
    recoveredAt?: string
  }[]
  deliveries: {
    deliveryId: string
    alertId: string
    ruleName: string
    channel: VendorAlertChannel
    status: 'Delivered' | 'Queued' | 'Processing' | 'RetryScheduled' | 'Succeeded' | 'Failed' | 'Skipped'
    notificationId?: string
    errorCode?: string
    createdAt: string
    completedAt?: string
  }[]
  activeCount: number
  failedDeliveryCount: number
  generatedAt: string
}


export type VendorDiagnosticLevel = 'Information' | 'Warning' | 'Error' | 'Critical'
export interface VendorDiagnosticsSnapshot {
  configured: boolean
  backend: string
  unavailableReason?: string
  groups: {
    fingerprint: string; title: string; category: string; highestLevel: VendorDiagnosticLevel
    service: string; occurrences: number; affectedCustomerCount: number; firstSeenAt: string
    lastSeenAt: string; stillOccurring: boolean; suggestedInvestigation: string
    latestTraceId?: string; latestCorrelationId?: string
  }[]
  entries: {
    timestamp: string; level: VendorDiagnosticLevel; service: string; instance?: string
    environment?: string; message: string; category: string; tenantId?: string
    traceId?: string; correlationId?: string
  }[]
  traces: VendorDiagnosticTrace[]
  services: string[]
  warningCount: number
  errorCount: number
  from: string
  to: string
  generatedAt: string
}

export interface VendorDiagnosticTrace {
  traceId: string
  correlationId?: string
  highestLevel: VendorDiagnosticLevel
  startedAt: string
  endedAt: string
  durationMilliseconds: number
  services: string[]
  eventCount: number
  failed: boolean
  timeline: VendorDiagnosticsSnapshot['entries']
}

export interface VendorIncidentDiagnosticsContext {
  incidentId: string
  sourceType: string
  sourceKey: string
  from: string
  to: string
  diagnostics: VendorDiagnosticsSnapshot
}
