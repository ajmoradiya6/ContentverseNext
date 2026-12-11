import * as Dialog from '@radix-ui/react-dialog'
import { Check, X } from 'lucide-react'
import { useEffect, useMemo, useState } from 'react'
import type { FormEvent } from 'react'
import type { SaveAccessProfileRequest } from '../../access/models'
import type { AccessProfileRecord, PermissionRecord, SeatPoolRecord } from '../../types'

interface AccessProfileDialogProps {
  open: boolean
  profile?: AccessProfileRecord
  permissions: PermissionRecord[]
  seatPools: SeatPoolRecord[]
  saving: boolean
  error?: string
  onOpenChange: (open: boolean) => void
  onSave: (profileCode: string, request: SaveAccessProfileRequest) => void
}

export function AccessProfileDialog({
  open, profile, permissions, seatPools, saving, error, onOpenChange, onSave,
}: AccessProfileDialogProps) {
  const [profileCode, setProfileCode] = useState('')
  const [displayName, setDisplayName] = useState('')
  const [description, setDescription] = useState('')
  const [seatPoolId, setSeatPoolId] = useState('')
  const [priority, setPriority] = useState(100)
  const [isActive, setIsActive] = useState(true)
  const [selectedPermissions, setSelectedPermissions] = useState<string[]>([])
  const [validation, setValidation] = useState<string>()

  useEffect(() => {
    if (!open) return
    setProfileCode(profile?.profileCode || '')
    setDisplayName(profile?.displayName || '')
    setDescription(profile?.description || '')
    setSeatPoolId(profile?.seatPoolId || '')
    setPriority(profile?.priority ?? 100)
    setIsActive(profile?.isActive ?? true)
    setSelectedPermissions(profile?.permissions || [])
    setValidation(undefined)
  }, [open, profile])

  const permissionGroups = useMemo(() => {
    const values = new Map<string, PermissionRecord[]>()
    for (const permission of permissions) {
      const key = permission.requiredFeatureCode || 'Platform administration'
      values.set(key, [...(values.get(key) || []), permission])
    }
    return [...values.entries()]
  }, [permissions])

  const submit = (event: FormEvent) => {
    event.preventDefault()
    const code = profileCode.trim()
    if (!/^[a-z0-9][a-z0-9._-]{1,99}$/.test(code)) {
      setValidation('Use 2-100 lowercase letters, numbers, dots, underscores, or hyphens.')
      return
    }
    if (!displayName.trim()) {
      setValidation('Display name is required.')
      return
    }
    onSave(code, {
      displayName: displayName.trim(),
      description: description.trim() || undefined,
      seatPoolId: seatPoolId || undefined,
      priority,
      isActive,
      permissions: selectedPermissions,
      expectedVersion: profile?.version,
    })
  }

  const togglePermission = (permissionCode: string) => {
    setSelectedPermissions(current => current.includes(permissionCode)
      ? current.filter(value => value !== permissionCode)
      : [...current, permissionCode])
  }

  return (
    <Dialog.Root open={open} onOpenChange={onOpenChange}>
      <Dialog.Portal>
        <Dialog.Overlay className="dialog-overlay" />
        <Dialog.Content className="dialog access-dialog">
          <div className="dialog__title-row">
            <div><Dialog.Title>{profile ? 'Edit access profile' : 'New access profile'}</Dialog.Title><Dialog.Description className="dialog__description">Combine licensed permissions with a reusable customer access level.</Dialog.Description></div>
            <Dialog.Close asChild><button className="icon-button" aria-label="Close"><X size={17} /></button></Dialog.Close>
          </div>
          <form onSubmit={submit}>
            <div className="form-grid">
              <label className="field"><span>Profile code</span><input value={profileCode} onChange={event => setProfileCode(event.target.value.toLowerCase())} disabled={Boolean(profile)} placeholder="document-viewer" /></label>
              <label className="field"><span>Display name</span><input value={displayName} onChange={event => setDisplayName(event.target.value)} placeholder="Document Viewer" /></label>
            </div>
            <label className="field"><span>Description</span><textarea rows={2} value={description} onChange={event => setDescription(event.target.value)} /></label>
            <div className="form-grid">
              <label className="field"><span>Seat pool</span><select value={seatPoolId} onChange={event => setSeatPoolId(event.target.value)}><option value="">No seat pool</option>{seatPools.map(pool => <option key={pool.seatPoolId} value={pool.seatPoolId}>{pool.displayName} ({pool.seatType})</option>)}</select></label>
              <label className="field"><span>Priority</span><input type="number" min={-10000} max={10000} value={priority} onChange={event => setPriority(Number(event.target.value))} /></label>
            </div>
            <label className="switch-row"><input type="checkbox" checked={isActive} onChange={event => setIsActive(event.target.checked)} /><span><strong>Active profile</strong><small>Inactive profiles grant no permissions.</small></span></label>
            <div className="permission-picker">
              <div className="permission-picker__heading"><strong>Permissions</strong><span>{selectedPermissions.length} selected</span></div>
              {permissionGroups.map(([feature, values]) => <section key={feature}><h3>{feature}</h3>{values.map(permission => <label key={permission.permissionCode} className="permission-option"><input type="checkbox" checked={selectedPermissions.includes(permission.permissionCode)} onChange={() => togglePermission(permission.permissionCode)} /><span className="checkbox-mark"><Check size={12} /></span><span><strong>{permission.displayName}</strong><small>{permission.description || permission.permissionCode}</small></span></label>)}</section>)}
            </div>
            {(validation || error) && <p className="form-error">{validation || error}</p>}
            <div className="dialog__actions"><Dialog.Close asChild><button type="button" className="button">Cancel</button></Dialog.Close><button className="button button--primary" disabled={saving}>{saving ? 'Saving...' : 'Save profile'}</button></div>
          </form>
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  )
}
