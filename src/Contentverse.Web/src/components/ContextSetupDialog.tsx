import * as Dialog from '@radix-ui/react-dialog'
import { zodResolver } from '@hookform/resolvers/zod'
import { Building2, Database } from 'lucide-react'
import { useForm } from 'react-hook-form'
import { z } from 'zod'
import { useWorkspace } from '../workspace/workspace-context'
import { Brand } from './Brand'

const schema = z.object({
  tenantId: z.string().trim().min(2, 'Tenant ID is required.').max(100),
  tenantName: z.string().trim().max(160),
})

type FormValue = z.infer<typeof schema>

export function ContextSetupDialog() {
  const workspace = useWorkspace()
  const { register, handleSubmit, formState: { errors } } = useForm<FormValue>({
    resolver: zodResolver(schema),
    defaultValues: { tenantId: '', tenantName: '' },
  })

  return (
    <Dialog.Root open={!workspace.selection}>
      <Dialog.Portal>
        <Dialog.Overlay className="dialog-overlay" />
        <Dialog.Content className="dialog context-dialog" aria-describedby="workspace-description">
          <Brand />
          <div className="dialog__heading">
            <Dialog.Title>Connect your workspace</Dialog.Title>
            <Dialog.Description className="dialog__description" id="workspace-description">
              Enter the tenant context supplied for this deployment.
            </Dialog.Description>
          </div>
          <form onSubmit={handleSubmit(value => workspace.setSelection({
            tenantId: value.tenantId,
            tenantName: value.tenantName || value.tenantId,
          }))}>
            <label className="field">
              <span>Tenant ID</span>
              <span className="input-with-icon"><Building2 size={16} /><input autoFocus autoComplete="organization" {...register('tenantId')} /></span>
              {errors.tenantId && <small className="field__error">{errors.tenantId.message}</small>}
            </label>
            <label className="field">
              <span>Tenant display name <small>Optional</small></span>
              <span className="input-with-icon"><Database size={16} /><input autoComplete="organization" {...register('tenantName')} /></span>
            </label>
            <button className="button button--primary button--full" type="submit">Continue</button>
          </form>
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  )
}
