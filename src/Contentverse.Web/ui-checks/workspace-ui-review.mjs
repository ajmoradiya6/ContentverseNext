import { chromium } from 'playwright'
import { mkdir } from 'node:fs/promises'
import { fileURLToPath } from 'node:url'
import path from 'node:path'

const here = path.dirname(fileURLToPath(import.meta.url))
const artifacts = path.join(here, 'artifacts')
await mkdir(artifacts, { recursive: true })

const roomId = '11111111-1111-4111-8111-111111111111'
const documents = [
  ['20f975c0-d759-4448-8988-feb4483c9ff1', 'Vendor Agreement - Northwind.pdf', 'application/pdf', 2841550, 'Active', 4, 1, 'Priya Shah', '2026-07-21T12:48:00Z'],
  ['79a6882b-bd1b-4c2d-b440-62105254097f', 'Q2 Compliance Review.docx', 'application/vnd.openxmlformats-officedocument.wordprocessingml.document', 918230, 'Active', 2, 0, 'Martin Lee', '2026-07-21T11:22:00Z'],
  ['421a9aa7-aa4f-43dc-b1c7-acdfcdab46e3', 'Invoice Batch 2026-0718.tiff', 'image/tiff', 12480420, 'Processing', 1, 0, 'Alicia Morgan', '2026-07-20T18:03:00Z'],
  ['a57b8c5d-a549-433c-a474-f33d120308fa', 'Employee Handbook.pdf', 'application/pdf', 4480500, 'Active', 7, 2, 'Martin Lee', '2026-07-19T16:40:00Z'],
  ['8451453d-7754-4fa1-a5ea-e45f40ff5709', 'Facilities Inspection.xlsx', 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet', 682415, 'Active', 3, 0, 'Priya Shah', '2026-07-18T14:15:00Z'],
  ['8a02c8c1-1409-49cb-a948-c1f8d931a59c', 'Retention Schedule.pdf', 'application/pdf', 1266700, 'Approved', 5, 0, 'Alicia Morgan', '2026-07-17T09:30:00Z'],
].map(([documentId, name, contentType, sizeBytes, status, versionNumber, revisionNumber, modifiedBy, modifiedAt]) => ({
  documentId,
  roomId,
  name,
  contentType,
  sizeBytes,
  status,
  rowVersion: versionNumber,
  currentVersionId: documentId,
  versionNumber,
  revisionNumber,
  modifiedBy,
  createdAt: '2026-06-03T14:00:00Z',
  modifiedAt,
}))

const bootstrap = {
  tenant: { tenantId: 'preview-enterprise', displayName: 'Northwind Operations', deploymentMode: 'OnPremises', status: 'Active' },
  administrationExperience: 'OnPremises',
  capabilities: {
    memberInvitations: false,
    subscriptionManagement: false,
    licenseImport: true,
    groupMappings: true,
    concurrentSeats: true,
  },
  user: { userId: 'preview-user', tenantId: 'preview-enterprise', displayName: 'Alicia Morgan', email: 'alicia@example.test', isActive: true, roles: ['DocumentManager'], externalGroups: ['Records Operations'] },
  rooms: [
    { roomId, tenantId: 'preview-enterprise', deploymentId: 'preview-deployment', roomCode: 'OPERATIONS', displayName: 'Operations Room', dataIsolationMode: 'SharedDatabase', status: 'Active' },
    { roomId: '22222222-2222-4222-8222-222222222222', tenantId: 'preview-enterprise', deploymentId: 'preview-deployment', roomCode: 'LEGAL', displayName: 'Legal Archive', dataIsolationMode: 'SharedDatabase', status: 'Active' },
  ],
}

const browser = await chromium.launch({ headless: true })
const errors = []

async function createPage(viewport) {
  const context = await browser.newContext({ viewport, deviceScaleFactor: 1 })
  await context.addInitScript(selection => {
    localStorage.setItem('contentverse.workspace.v1', JSON.stringify(selection))
  }, { tenantId: 'preview-enterprise', tenantName: 'Northwind Operations', roomId })

  await context.route('**/backend/api/workspace/bootstrap', route => route.fulfill({ json: bootstrap }))
  await context.route('**/backend/api/documents/*', route => {
    const id = route.request().url().split('/').at(-1)
    const item = documents.find(document => document.documentId === id) || documents[0]
    return route.fulfill({ json: {
      document: item,
      version: { versionId: item.documentId, versionNumber: item.versionNumber, revisionNumber: item.revisionNumber, state: 'Committed', comment: 'Current approved copy', createdBy: item.modifiedBy, createdAt: item.modifiedAt },
      artifacts: [{ artifactId: '33333333-3333-4333-8333-333333333333', artifactType: 'Original', originalFileName: item.name, mediaType: item.contentType, sizeBytes: item.sizeBytes, plaintextSha256: 'preview', createdAt: item.modifiedAt }],
    } })
  })
  await context.route('**/backend/api/documents/?*', route => route.fulfill({ json: { items: documents, total: documents.length, skip: 0, take: 25 } }))

  const page = await context.newPage()
  page.on('console', message => { if (message.type() === 'error') errors.push(message.text()) })
  page.on('pageerror', error => errors.push(error.message))
  await page.goto('http://localhost:5173/documents', { waitUntil: 'networkidle' })
  await page.getByRole('heading', { name: 'Documents' }).waitFor()
  return { context, page }
}

const desktop = await createPage({ width: 1440, height: 980 })
await desktop.page.screenshot({ path: path.join(artifacts, 'documents-desktop.png'), fullPage: true })
await desktop.page.getByText('Vendor Agreement - Northwind.pdf').click()
await desktop.page.getByLabel('Document details').waitFor()
await desktop.page.screenshot({ path: path.join(artifacts, 'documents-detail.png'), fullPage: true })

const mobile = await createPage({ width: 390, height: 844 })
await mobile.page.screenshot({ path: path.join(artifacts, 'documents-mobile.png'), fullPage: true })

for (const target of [desktop.page, mobile.page]) {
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
await mobile.context.close()
await browser.close()

if (errors.length) {
  console.error(errors.join('\n'))
  process.exitCode = 1
} else {
  console.log(`UI review passed. Screenshots: ${artifacts}`)
}
