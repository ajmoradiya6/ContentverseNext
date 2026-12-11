export interface OfficePreviewPayload {
  schema: 'contentverse.office.document.v1' | 'contentverse.office.spreadsheet.v1'
  canEdit: boolean
  content: object
}

export interface OfficeViewerProps {
  payload: OfficePreviewPayload
  onReady: () => void
  onError: (message: string) => void
}
