export interface CaptureManifestFileReference {
  path: string
  ordinal: number
  uri?: string
  fileName?: string
  mediaType?: string
  sha256?: string
}

export interface CaptureManifestDocument {
  externalId: string
  documentName: string
  documentType?: string
  indexFields: Record<string, string | null>
  files: CaptureManifestFileReference[]
}

export interface CaptureBatchManifest {
  schemaVersion: '1.0'
  batchId: string
  documents: CaptureManifestDocument[]
}

const maximumDocuments = 10_000
const maximumFiles = 10_000
const maximumFields = 100

export function parseCaptureBatchManifest(text: string): CaptureBatchManifest {
  let value: unknown
  try { value = JSON.parse(text) }
  catch { throw new Error('The batch manifest is not valid JSON.') }
  return validateCaptureBatchManifest(value)
}

export async function parseCaptureBatchManifestFile(file: File): Promise<CaptureBatchManifest> {
  if (!/\.(jsonl|ndjson)$/i.test(file.name)) return parseCaptureBatchManifest(await file.text())

  const reader = file.stream().getReader()
  const decoder = new TextDecoder()
  const documents: unknown[] = []
  let header: Record<string, unknown> | undefined
  let buffer = ''
  let lineNumber = 0

  const consumeLine = (rawLine: string) => {
    lineNumber += 1
    const line = rawLine.trim()
    if (!line) return
    let record: unknown
    try { record = JSON.parse(line) }
    catch { throw new Error(`The JSONL manifest contains invalid JSON on line ${lineNumber}.`) }
    if (!isObject(record)) throw new Error(`JSONL line ${lineNumber} must contain one object.`)
    if (!header) {
      if (record.recordType !== 'batch')
        throw new Error("The first JSONL record must have recordType 'batch'.")
      header = record
      return
    }
    if (record.recordType != null && record.recordType !== 'document')
      throw new Error(`JSONL line ${lineNumber} has an unsupported recordType.`)
    const { recordType: _, ...document } = record
    documents.push(document)
    if (documents.length > maximumDocuments)
      throw new Error(`A manifest partition cannot contain more than ${maximumDocuments.toLocaleString()} documents.`)
  }

  while (true) {
    const { done, value } = await reader.read()
    buffer += decoder.decode(value, { stream: !done })
    const lines = buffer.split(/\r?\n/)
    buffer = lines.pop() || ''
    for (const line of lines) consumeLine(line)
    if (done) break
  }
  if (buffer.trim()) consumeLine(buffer)
  if (!header) throw new Error('The JSONL manifest is empty.')
  return validateCaptureBatchManifest({
    schemaVersion: header.schemaVersion,
    batchId: header.batchId,
    documents,
  })
}

function validateCaptureBatchManifest(value: unknown): CaptureBatchManifest {
  if (!isObject(value)) throw new Error('The batch manifest must contain one JSON object.')
  if (value.schemaVersion !== '1.0') throw new Error("The batch manifest schemaVersion must be '1.0'.")
  const batchId = requiredIdentifier(value.batchId, 'batchId', 120)
  if (!Array.isArray(value.documents) || !value.documents.length)
    throw new Error('The batch manifest must contain at least one document.')
  if (value.documents.length > maximumDocuments)
    throw new Error(`A manifest partition cannot contain more than ${maximumDocuments.toLocaleString()} documents.`)

  const externalIds = new Set<string>()
  const referencedPaths = new Set<string>()
  let fileCount = 0
  const documents = value.documents.map((candidate, documentIndex): CaptureManifestDocument => {
    if (!isObject(candidate)) throw new Error(`Document ${documentIndex + 1} must be an object.`)
    const externalId = requiredIdentifier(candidate.externalId, `Document ${documentIndex + 1} externalId`, 200)
    if (!externalIds.add(externalId.toLocaleLowerCase()))
      throw new Error(`The externalId '${externalId}' is duplicated.`)
    const documentName = requiredIdentifier(candidate.documentName, `Document ${documentIndex + 1} documentName`, 255)
    if (/[\\/]/.test(documentName))
      throw new Error(`Document '${externalId}' documentName cannot contain a path separator.`)
    const documentType = candidate.documentType == null ? undefined
      : requiredIdentifier(candidate.documentType, `Document ${documentIndex + 1} documentType`, 200)
    if (!isObject(candidate.indexFields))
      throw new Error(`Document '${externalId}' indexFields must be an object.`)
    const entries = Object.entries(candidate.indexFields)
    if (entries.length > maximumFields)
      throw new Error(`Document '${externalId}' cannot contain more than ${maximumFields} index fields.`)
    const indexFields: Record<string, string | null> = {}
    for (const [key, fieldValue] of entries) {
      if (!key.trim() || key.length > 128 || /[\\/\0]/.test(key))
        throw new Error(`Document '${externalId}' contains an invalid index-field key.`)
      if (fieldValue !== null && typeof fieldValue !== 'string' && typeof fieldValue !== 'number' && typeof fieldValue !== 'boolean')
        throw new Error(`Document '${externalId}' field '${key}' must be a string, number, boolean, or null.`)
      indexFields[key] = fieldValue == null ? null : JSON.stringify(fieldValue)
    }
    if (!Array.isArray(candidate.files) || !candidate.files.length)
      throw new Error(`Document '${externalId}' must reference at least one file.`)
    const files = candidate.files.map((item, fileIndex): CaptureManifestFileReference => {
      const object = isObject(item) ? item : undefined
      const uri = object?.uri == null ? undefined : validateRemoteUri(object.uri, `Document '${externalId}' file ${fileIndex + 1}`)
      const fileName = uri ? requiredIdentifier(object?.fileName || remoteFileName(uri), `Document '${externalId}' remote fileName`, 512) : undefined
      const mediaType = uri ? requiredMediaType(object?.mediaType, fileName!) : undefined
      const sha256 = object?.sha256 == null ? undefined : requiredSha256(object.sha256, `Document '${externalId}' remote sha256`)
      const rawPath = typeof item === 'string' ? item : object?.path || (uri ? `remote/${externalId}/${fileIndex + 1}-${fileName}` : undefined)
      const path = normalizeManifestPath(rawPath, `Document '${externalId}' file ${fileIndex + 1}`)
      if (!referencedPaths.add(path.toLocaleLowerCase()))
        throw new Error(`The file '${path}' is referenced more than once.`)
      return { path, ordinal: fileIndex + 1, uri, fileName, mediaType, sha256 }
    })
    fileCount += files.length
    return { externalId, documentName, documentType, indexFields, files }
  })
  if (fileCount > maximumFiles)
    throw new Error(`A manifest partition cannot reference more than ${maximumFiles.toLocaleString()} files.`)
  return { schemaVersion: '1.0', batchId, documents }
}

export function normalizeManifestPath(value: unknown, label = 'File path') {
  if (typeof value !== 'string') throw new Error(`${label} is required.`)
  const path = value.trim().replace(/\\/g, '/').replace(/^\.\//, '')
  if (!path || path.length > 1000 || path.startsWith('/') || /^[a-z]:\//i.test(path) || path.includes('\0') ||
      path.split('/').some(segment => !segment || segment === '.' || segment === '..'))
    throw new Error(`${label} must be a safe relative path.`)
  return path
}

function requiredIdentifier(value: unknown, label: string, maximumLength: number) {
  if (typeof value !== 'string' || !value.trim() || value.trim().length > maximumLength || /[\0\r\n]/.test(value))
    throw new Error(`${label} is required and cannot exceed ${maximumLength} characters.`)
  return value.trim()
}

function validateRemoteUri(value: unknown, label: string) {
  if (typeof value !== 'string' || value.length > 4096) throw new Error(`${label} uri is invalid.`)
  let uri: URL
  try { uri = new URL(value) } catch { throw new Error(`${label} uri is invalid.`) }
  if (uri.protocol !== 'https:' || uri.username || uri.password || uri.hash)
    throw new Error(`${label} uri must be an HTTPS URL without embedded credentials or a fragment.`)
  return uri.toString()
}

function remoteFileName(uri: string) {
  const name = new URL(uri).pathname.split('/').filter(Boolean).pop()
  return name ? decodeURIComponent(name) : ''
}

function requiredMediaType(value: unknown, fileName: string) {
  const inferred = /\.pdf$/i.test(fileName) ? 'application/pdf'
    : /\.png$/i.test(fileName) ? 'image/png'
      : /\.tiff?$/i.test(fileName) ? 'image/tiff'
        : /\.jpe?g$/i.test(fileName) ? 'image/jpeg' : ''
  const mediaType = typeof value === 'string' && value.trim() ? value.trim().toLowerCase() : inferred
  if (!['application/pdf', 'image/png', 'image/tiff', 'image/jpeg'].includes(mediaType))
    throw new Error(`Remote file '${fileName}' requires a supported mediaType.`)
  return mediaType
}

function requiredSha256(value: unknown, label: string) {
  if (typeof value !== 'string' || !/^[a-f0-9]{64}$/i.test(value)) throw new Error(`${label} must contain 64 hexadecimal characters.`)
  return value.toLowerCase()
}

function isObject(value: unknown): value is Record<string, unknown> {
  return Boolean(value) && typeof value === 'object' && !Array.isArray(value)
}
