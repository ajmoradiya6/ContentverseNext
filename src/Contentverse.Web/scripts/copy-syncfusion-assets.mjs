import { cp, mkdir, rm } from 'node:fs/promises'
import { fileURLToPath } from 'node:url'

const source = fileURLToPath(new URL(
  '../node_modules/@syncfusion/ej2-pdfviewer/dist/ej2-pdfviewer-lib/',
  import.meta.url,
))
const destination = fileURLToPath(new URL('../public/ej2-pdfviewer-lib/', import.meta.url))

await mkdir(destination, { recursive: true })
await rm(destination, { recursive: true, force: true })
await cp(source, destination, { recursive: true })
