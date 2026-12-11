import type { ApplicationUser } from './types'

const tenantAdministratorPermission = 'platform.tenant-admin'
const tenantAdministratorRole = 'TenantAdmin'

export function isTenantAdministrator(user?: ApplicationUser): boolean {
  return Boolean(
    user?.permissions?.includes(tenantAdministratorPermission)
    || user?.roles?.includes(tenantAdministratorRole),
  )
}

export function canViewAdministration(user?: ApplicationUser): boolean {
  return isTenantAdministrator(user)
    || Boolean(user?.permissions?.includes('licensing.manage'))
}

export function canViewForms(user?: ApplicationUser): boolean {
  return isTenantAdministrator(user)
    || Boolean(user?.permissions?.some(permission => permission === 'forms.view' || permission === 'forms.manage'))
}

export function withoutTenantAdministratorAccess(user: ApplicationUser): ApplicationUser {
  return {
    ...user,
    permissions: user.permissions.filter(permission => permission !== tenantAdministratorPermission),
    roles: user.roles.filter(role => role !== tenantAdministratorRole),
  }
}
