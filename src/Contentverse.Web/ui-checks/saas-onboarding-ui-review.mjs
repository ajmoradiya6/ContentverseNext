import { chromium } from 'playwright'
import { mkdir } from 'node:fs/promises'
import { fileURLToPath } from 'node:url'
import path from 'node:path'

const here = path.dirname(fileURLToPath(import.meta.url))
const artifacts = path.join(here, 'artifacts')
await mkdir(artifacts, { recursive: true })

const runtime = {
  apiBaseUrl: '/backend',
  deploymentMode: 'Saas',
  oidc: {
    enabled: false,
    authority: '',
    clientId: '',
    scope: 'openid profile email',
    redirectUri: 'http://127.0.0.1:5173/auth/callback',
    postLogoutRedirectUri: 'http://127.0.0.1:5173/',
  },
}
const organizations = [
  {
    tenantId: 'org-acme',
    tenantName: 'Acme Records',
    subscriptionStatus: 'Active',
    contentRole: 'Member',
    isTenantAdministrator: true,
  },
  {
    tenantId: 'org-northwind',
    tenantName: 'Northwind Legal',
    subscriptionStatus: 'Setup',
    isTenantAdministrator: true,
  },
]
const invitation = {
  invitationId: '11111111-1111-4111-8111-111111111111',
  tenantId: 'org-acme',
  tenantName: 'Acme Records',
  email: 'new.member@example.com',
  displayName: 'New Member',
  contentRole: 'Member',
  isTenantAdministrator: false,
  status: 'Pending',
  expiresAt: '2026-07-30T12:00:00Z',
}

const browser = await chromium.launch({ headless: true })
const errors = []

async function createPage(viewport) {
  const context = await browser.newContext({ viewport, deviceScaleFactor: 1 })
  await context.route('**/app-config.json', route => route.fulfill({ json: runtime }))
  await context.route('**/backend/api/saas/organizations', route => route.fulfill({ json: organizations }))
  await context.route('**/backend/api/saas/invitations/review-token', route => route.fulfill({ json: invitation }))
  const page = await context.newPage()
  page.on('console', message => { if (message.type() === 'error') errors.push(message.text()) })
  page.on('pageerror', error => errors.push(error.message))
  return { context, page }
}

const desktop = await createPage({ width: 1440, height: 960 })
await desktop.page.goto('http://127.0.0.1:5173/organizations', { waitUntil: 'networkidle' })
await desktop.page.getByRole('heading', { name: 'Choose an organization' }).waitFor()
await desktop.page.screenshot({ path: path.join(artifacts, 'saas-organizations-desktop.png'), fullPage: true })
await desktop.page.getByRole('button', { name: /Create your organization/ }).click()
await desktop.page.getByLabel('Organization name').waitFor()
await desktop.page.screenshot({ path: path.join(artifacts, 'saas-create-organization.png'), fullPage: true })

const invitationPage = await createPage({ width: 1440, height: 960 })
await invitationPage.page.goto('http://127.0.0.1:5173/invite/review-token', { waitUntil: 'networkidle' })
await invitationPage.page.getByRole('heading', { name: 'Join Acme Records' }).waitFor()
await invitationPage.page.screenshot({ path: path.join(artifacts, 'saas-invitation-desktop.png'), fullPage: true })

const mobile = await createPage({ width: 390, height: 844 })
await mobile.page.goto('http://127.0.0.1:5173/organizations', { waitUntil: 'networkidle' })
await mobile.page.getByRole('heading', { name: 'Choose an organization' }).waitFor()
await mobile.page.screenshot({ path: path.join(artifacts, 'saas-organizations-mobile.png'), fullPage: true })

for (const target of [desktop.page, invitationPage.page, mobile.page]) {
  const dimensions = await target.evaluate(() => ({
    viewportWidth: window.innerWidth,
    pageWidth: document.documentElement.scrollWidth,
    bodyWidth: document.body.scrollWidth,
  }))
  if (dimensions.pageWidth > dimensions.viewportWidth || dimensions.bodyWidth > dimensions.viewportWidth) {
    errors.push(`Horizontal page overflow: ${JSON.stringify(dimensions)}`)
  }
}

await desktop.context.close()
await invitationPage.context.close()
await mobile.context.close()
await browser.close()

if (errors.length) {
  console.error(errors.join('\n'))
  process.exitCode = 1
} else {
  console.log(`SaaS onboarding UI review passed. Screenshots: ${artifacts}`)
}
