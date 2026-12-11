interface OtherEditingWork {
  activeFileEditors: number
  dirtyFiles: number
  fileDrafts: number
  pendingFiles: number
  viewerEdited: boolean
}

// Release first: a failed request leaves the metadata draft available for retry.
export async function cancelMetadataUpdate(work: OtherEditingWork, actions: {
  releaseLease: () => Promise<void>
  discardMetadata: (hasOtherChanges: boolean) => void
}) {
  const hasOtherChanges = work.dirtyFiles > 0 || work.fileDrafts > 0 || work.pendingFiles > 0 || work.viewerEdited
  if (work.activeFileEditors === 0 && !hasOtherChanges) await actions.releaseLease()
  actions.discardMetadata(hasOtherChanges)
}
