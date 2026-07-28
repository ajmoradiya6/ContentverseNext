export interface SaveAccessProfileRequest {
  displayName: string
  description?: string
  seatPoolId?: string
  priority: number
  isActive: boolean
  permissions: string[]
  expectedVersion?: number
}

export interface SaveGroupMappingRequest {
  providerId: string
  externalGroupId: string
  externalGroupPath?: string
  accessProfileId: string
  priority: number
  isActive: boolean
  expectedVersion?: number
}
