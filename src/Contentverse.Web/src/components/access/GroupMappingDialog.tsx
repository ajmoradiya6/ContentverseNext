import * as Dialog from '@radix-ui/react-dialog'
import { X } from 'lucide-react'
import { useEffect, useState } from 'react'
import type { FormEvent } from 'react'
import type { SaveGroupMappingRequest } from '../../access/models'
import type { AccessProfileRecord, ExternalGroupMappingRecord } from '../../types'

interface GroupMappingDialogProps {
  open: boolean
  mapping?: ExternalGroupMappingRecord
  profiles: AccessProfileRecord[]
  groupSuggestions: string[]
  saving: boolean
  error?: string
  onOpenChange: (open: boolean) => void
  onSave: (mappingId: string, request: SaveGroupMappingRequest) => void
}

export function GroupMappingDialog({ open, mapping, profiles, groupSuggestions, saving, error, onOpenChange, onSave }: GroupMappingDialogProps) {
  const [providerId, setProviderId] = useState('keycloak')
  const [groupId, setGroupId] = useState('')
  const [groupPath, setGroupPath] = useState('')
  const [profileId, setProfileId] = useState('')
  const [priority, setPriority] = useState(100)
  const [isActive, setIsActive] = useState(true)
  const [validation, setValidation] = useState<string>()

  useEffect(() => {
    if (!open) return
    setProviderId(mapping?.providerId || 'keycloak')
    setGroupId(mapping?.externalGroupId || '')
    setGroupPath(mapping?.externalGroupPath || '')
    setProfileId(mapping?.accessProfileId || profiles.find(profile => profile.isActive)?.accessProfileId || '')
    setPriority(mapping?.priority ?? 100)
    setIsActive(mapping?.isActive ?? true)
    setValidation(undefined)
  }, [mapping, open, profiles])

  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (!providerId.trim() || !groupId.trim() || !profileId) {
      setValidation('Provider, external group, and access profile are required.')
      return
    }
    onSave(mapping?.mappingId || crypto.randomUUID(), {
      providerId: providerId.trim(),
      externalGroupId: groupId.trim(),
      externalGroupPath: groupPath.trim() || groupId.trim(),
      accessProfileId: profileId,
      priority,
      isActive,
      expectedVersion: mapping?.version,
    })
  }

  return (
    <Dialog.Root open={open} onOpenChange={onOpenChange}>
      <Dialog.Portal>
        <Dialog.Overlay className="dialog-overlay" />
        <Dialog.Content className="dialog access-dialog access-dialog--mapping">
          <div className="dialog__title-row"><div><Dialog.Title>{mapping ? 'Edit group mapping' : 'Map identity group'}</Dialog.Title><Dialog.Description className="dialog__description">Resolve an exact provider group claim to a licensed access profile.</Dialog.Description></div><Dialog.Close asChild><button className="icon-button" aria-label="Close"><X size={17} /></button></Dialog.Close></div>
          <form onSubmit={submit}>
            <label className="field"><span>Identity provider</span><input value={providerId} onChange={event => setProviderId(event.target.value)} placeholder="keycloak" /></label>
            <label className="field"><span>External group identifier</span><input list="external-group-suggestions" value={groupId} onChange={event => { setGroupId(event.target.value); if (!groupPath) setGroupPath(event.target.value) }} placeholder="/Contentverse/DocumentUsers" /><datalist id="external-group-suggestions">{groupSuggestions.map(group => <option key={group} value={group} />)}</datalist><small>Must exactly match the validated token group claim.</small></label>
            <label className="field"><span>Display path</span><input value={groupPath} onChange={event => setGroupPath(event.target.value)} placeholder="/Contentverse/DocumentUsers" /></label>
            <label className="field"><span>Access profile</span><select value={profileId} onChange={event => setProfileId(event.target.value)}><option value="">Select profile</option>{profiles.map(profile => <option key={profile.accessProfileId} value={profile.accessProfileId}>{profile.displayName}</option>)}</select></label>
            <div className="form-grid"><label className="field"><span>Priority</span><input type="number" min={-10000} max={10000} value={priority} onChange={event => setPriority(Number(event.target.value))} /></label><label className="switch-row switch-row--compact"><input type="checkbox" checked={isActive} onChange={event => setIsActive(event.target.checked)} /><span><strong>Active mapping</strong><small>Inactive mappings are ignored.</small></span></label></div>
            {(validation || error) && <p className="form-error">{validation || error}</p>}
            <div className="dialog__actions"><Dialog.Close asChild><button type="button" className="button">Cancel</button></Dialog.Close><button className="button button--primary" disabled={saving}>{saving ? 'Saving...' : 'Save mapping'}</button></div>
          </form>
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  )
}
