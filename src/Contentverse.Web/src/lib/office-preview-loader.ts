// Tracks content separately from React callbacks and editable/read-only state.
// Reopening identical content would discard local edits and undo history.
export function createOfficePreviewLoader() {
  let ready = false
  let applied: object | undefined
  return {
    created() { ready = true },
    load(content: object, open: (content: object) => void) {
      if (!ready || applied === content) return
      open(content)
      applied = content
    },
  }
}
