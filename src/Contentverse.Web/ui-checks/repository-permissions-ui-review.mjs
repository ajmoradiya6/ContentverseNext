import { chromium } from 'playwright'
import { mkdir } from 'node:fs/promises'
import { fileURLToPath } from 'node:url'
import path from 'node:path'

const here = path.dirname(fileURLToPath(import.meta.url))
const artifacts = path.join(here, 'artifacts')
await mkdir(artifacts, { recursive: true })

const tenantId = 'permission-review'
const roomId = '11111111-1111-4111-8111-111111111111'
const folderId = '44444444-4444-4444-8444-444444444444'
const userId = '22222222-2222-4222-8222-222222222222'
const roleId = '33333333-3333-4333-8333-333333333333'
const generatedAt = '2026-08-16T20:00:00Z'
const baseUrl = process.env.CONTENTVERSE_UI_BASE_URL || 'http://localhost:5173'
const trace = [
  ['Account', 'Passed', 'The canonical account is active.'],
  ['Product entitlement', 'Passed', 'The access profile permits this product capability.'],
  ['Repository scope', 'Configured', 'The nearest room or folder access list is evaluated.'],
  ['Matching assignments', 'Matched', 'The HR Contributors group matches this user.'],
  ['Final decision', 'Allowed', 'The Contributor role includes this permission.'],
].map(([stage, result, summary]) => ({ stage, result, summary, evidence: [] }))
const permissions = [
  { permissionCode: 'repository.browse', displayName: 'Browse repository', category: 'Repository', allowed: true, reasonCode: 'RoleGranted', reason: 'A matching repository role includes this permission.', matchedAssignments: ['HR Contributors — Contributor'], trace },
  { permissionCode: 'document.delete', displayName: 'Delete documents', category: 'Documents', allowed: false, reasonCode: 'RolePermissionMissing', reason: 'Matching roles do not include this permission.', matchedAssignments: ['HR Contributors — Contributor'], trace: trace.map(step => step.stage === 'Final decision' ? { ...step, result: 'Denied', summary: 'The Contributor role does not include this permission.' } : step) },
]

const browser = await chromium.launch({ headless: true })
const errors = []

async function review(deploymentMode) {
  const isSaas = deploymentMode === 'Saas'
  const context = await browser.newContext({ viewport: { width: 1440, height: 1000 }, deviceScaleFactor: 1 })
  await context.addInitScript(value => localStorage.setItem(
    `contentverse.workspace.${value.deploymentMode.toLowerCase()}.v1`,
    JSON.stringify(value.selection)), {
    deploymentMode, selection: { tenantId, tenantName: 'Contoso Records', roomId },
  })
  await context.route('**/app-config.json', route => route.fulfill({ json: {
    apiBaseUrl: '/backend', deploymentMode,
    oidc: { enabled: false, authority: '', clientId: '', scope: 'openid profile email', redirectUri: '', postLogoutRedirectUri: '' },
  } }))
  await context.route('**/backend/**', route => {
    const url = new URL(route.request().url())
    const pathname = url.pathname
    if (pathname.endsWith('/api/workspace/bootstrap')) return route.fulfill({ json: {
      tenant: { tenantId, displayName: 'Contoso Records', deploymentMode, status: 'Active' },
      administrationExperience: deploymentMode,
      capabilities: { memberInvitations: isSaas, subscriptionManagement: isSaas, licenseImport: !isSaas, groupMappings: !isSaas, concurrentSeats: !isSaas },
      user: { userId, tenantId, displayName: 'Akshay Admin', email: 'admin@example.test', isActive: true, roles: ['TenantAdmin', 'DocumentManager'], permissions: ['platform.tenant-admin', 'documents.manage'], accessProfiles: [], externalGroups: isSaas ? [] : ['CONTOSO\\HR'] },
      rooms: [{ roomId, tenantId, deploymentId: 'preview', roomCode: 'HR', displayName: 'Human Resources', dataIsolationMode: 'SharedDatabase', status: 'Active' }],
    } })
    if (pathname.endsWith('/definitions')) return route.fulfill({ json: [
      { permissionCode: 'repository.browse', displayName: 'Browse repository', description: 'See repository items.', category: 'Repository' },
      { permissionCode: 'document.delete', displayName: 'Delete documents', description: 'Delete repository items.', category: 'Documents' },
    ] })
    if (pathname.endsWith('/roles')) return route.fulfill({ json: [{ repositoryRoleId: roleId, roleCode: 'contributor', displayName: 'Contributor', description: 'Contribute content.', isSystem: true, isActive: true, rowVersion: 1, permissions: ['repository.browse'] }] })
    if (pathname.endsWith('/groups')) return route.fulfill({ json: [] })
    if (pathname.endsWith('/principals')) return route.fulfill({ json: [{ subjectType: 'User', subjectId: userId, displayName: 'Jordan Lee', detail: 'jordan@example.test', source: 'Canonical' }] })
    if (pathname.endsWith('/api/admin/repository-permissions/rooms')) return route.fulfill({ json: [{ roomId, tenantId, deploymentId: 'preview', roomCode: 'HR', displayName: 'Human Resources', dataIsolationMode: 'SharedDatabase', status: 'Active' }] })
    if (pathname.endsWith('/folders')) return route.fulfill({ json: [{ folderId, path: 'Employee Records / Payroll' }] })
    if (pathname.endsWith('/check-access')) return route.fulfill({ json: {
      userId, userDisplayName: 'Jordan Lee', userEmail: 'jordan@example.test', userActive: true,
      roomId, resourceName: 'Human Resources', sourceType: 'Room', sourceId: roomId, sourceName: 'Human Resources', hasSecurityScope: true,
      repositoryGroups: ['HR Contributors'], externalGroups: isSaas ? [] : ['CONTOSO\\HR'], externalGroupsObservedAt: generatedAt,
      accessProfiles: ['Content Manager'], productPermissions: ['documents.view', 'documents.manage'], permissions, generatedAt,
    } })
    if (pathname.endsWith('/simulate-access')) return route.fulfill({ json: {
      current: {}, scenario: 'Direct No Access at Human Resources',
      simulatedPermissions: permissions.map(permission => ({ ...permission, allowed: false, reasonCode: 'SimulationNoAccess', reason: 'The simulated No Access assignment overrides every allowed role.', trace: permission.trace.map(step => step.stage === 'Final decision' ? { ...step, result: 'Denied', summary: 'No Access has highest priority.' } : step) })),
      allowedBefore: 1, allowedAfter: 0, newlyAllowed: [], newlyDenied: ['repository.browse'], isPersisted: false, generatedAt,
    } })
    if (pathname.includes('/api/me/notifications')) return route.fulfill({ json: { items: [], unreadCount: 0 } })
    if (pathname.endsWith('/api/me/preferences/')) return route.fulfill({ json: { values: [] } })
    if (pathname.endsWith('/admin/saas/rooms/overview')) return route.fulfill({ json: {
      summary: { totalRooms: 1, activeRooms: 1, archivedRooms: 0, assignedUsers: 0 },
      rooms: [{ roomId, roomCode: 'HR', displayName: 'Human Resources', description: 'Restricted employee records', status: 'Active', memberCount: 0, documentCount: 12, storageBytes: 2048, configurationOverrideCount: 0, createdAt: generatedAt, updatedAt: generatedAt, lastActivityAt: generatedAt }],
    } })
    if (pathname.endsWith('/api/repository/access/')) {
      const selectedFolderId = url.searchParams.get('folderId')
      return route.fulfill({ json: selectedFolderId ? {
        roomId, folderId: selectedFolderId, resourceName: 'Payroll', hasLocalOverride: true,
        sourceType: 'Folder', sourceId: selectedFolderId, sourceName: 'Payroll', localVersion: 2,
        canManageAccess: true, assignments: [],
      } : {
        roomId, resourceName: 'Human Resources', hasLocalOverride: true, sourceType: 'Room', sourceId: roomId,
        sourceName: 'Human Resources', localVersion: 1, canManageAccess: true, assignments: [],
      } })
    }
    return route.fulfill({ json: [] })
  })

  const page = await context.newPage()
  page.setDefaultTimeout(10000)
  page.on('console', message => { if (message.type() === 'error') errors.push(`${deploymentMode}: ${message.text()}`) })
  page.on('pageerror', error => errors.push(`${deploymentMode}: ${error.message}`))
  await page.goto(`${baseUrl}/administration/permissions`, { waitUntil: 'networkidle' })
  try {
    await page.getByRole('heading', { name: 'Access & Permissions' }).waitFor()
  } catch (error) {
    const visibleText = (await page.locator('body').innerText()).slice(0, 1000)
    throw new Error(`${deploymentMode} permission page did not load at ${page.url()}. Visible text: ${visibleText}. Browser errors: ${errors.join(' | ')}`, { cause: error })
  }
  await page.getByRole('tab', { name: 'Check access' }).click()
  await page.getByRole('region', { name: 'Effective access report' }).waitFor()
  await page.getByLabel('Direct assignment').selectOption('NoAccess')
  await page.getByRole('button', { name: 'Run simulation' }).click()
  await page.getByRole('status').filter({ hasText: 'Direct No Access' }).waitFor()
  const why = page.getByRole('button', { name: 'Why this result?' }).first()
  const traceId = await why.getAttribute('aria-controls')
  await why.focus()
  await why.press('Enter')
  const traceRegion = page.locator(`#${traceId}`)
  await traceRegion.waitFor()
  if (await traceRegion.locator(':scope > div').count() !== 5) errors.push(`${deploymentMode}: decision trace does not contain five stages`)
  if (await page.locator(`[aria-controls="${traceId}"]`).getAttribute('aria-expanded') !== 'true') errors.push(`${deploymentMode}: decision trace did not expose expanded state`)
  const dimensions = await page.evaluate(() => ({ viewport: innerWidth, document: document.documentElement.scrollWidth }))
  if (dimensions.document > dimensions.viewport) errors.push(`${deploymentMode}: horizontal overflow ${JSON.stringify(dimensions)}`)
  await page.screenshot({ path: path.join(artifacts, `repository-permissions-${deploymentMode.toLowerCase()}.png`), fullPage: true })
  if (isSaas) {
    await page.goto(`${baseUrl}/administration/rooms`, { waitUntil: 'networkidle' })
    await page.getByRole('heading', { name: 'Rooms', exact: true }).waitFor()
    await page.getByRole('button', { name: 'Actions for Human Resources' }).click()
    await page.getByRole('menuitem', { name: 'Manage repository access' }).click()
    await page.getByRole('heading', { name: 'Manage room access' }).waitFor()
    await page.getByText('Administrative recovery entry').waitFor()
    await page.getByLabel('Repository location').selectOption(folderId)
    await page.getByText('Payroll', { exact: true }).waitFor()
    await page.getByRole('button', { name: 'Use parent access' }).waitFor()
    await page.screenshot({ path: path.join(artifacts, 'repository-room-admin-recovery.png'), fullPage: true })
  }
  await context.close()
}

await review('Saas')
await review('OnPremises')
await browser.close()

if (errors.length) {
  console.error(errors.join('\n'))
  process.exitCode = 1
} else {
  console.log(`Repository permission UI review passed for SaaS and on-premises. Screenshots: ${artifacts}`)
}
