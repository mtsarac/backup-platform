import { useState } from 'react'
import { tx, useLanguage } from '@/lib/i18n'
import { Button } from '@/components/ui/button'
import { FormGrid, Question } from '@/features/backup-jobs/job-form-fields'
import { MultiDestinationPicker } from '@/features/storage-connections/multi-destination-picker'
import { AddDiskDialog } from '@/features/local-disks/add-disk-dialog'
import type { JobFormState } from '@/features/backup-jobs/use-job-form'

const addableProviders = [['google-drive', 'Google Drive'], ['sftp', 'SFTP'], ['s3', 'S3']] as const

export function StorageStep({ form, onAddStorage }: { form: JobFormState; onAddStorage?: (provider: string) => void }) {
  useLanguage()
  const { errors, setConfiguration, picker } = form
  const { configuration } = form.values
  const [addingDisk, setAddingDisk] = useState(false)
  return <>
    <Question compact={Boolean(form.job)} title={tx("Yedek nereye yazılsın?")} why={tx("Yedeğin güvenle saklanacağı yeri seçmeniz gerekir; seçmezseniz varsayılan depolama kullanılır.")}>
      <div role="group" aria-label={tx('Yeni depolama hedefi ekle')} className="mb-4 flex flex-wrap gap-2">
        <Button type="button" variant="outline" size="sm" disabled={!form.values.agentId} onClick={() => setAddingDisk(true)}>{tx('Yerel disk ekle')}</Button>
        {addableProviders.map(([provider, label]) => <Button key={provider} type="button" variant="outline" size="sm" onClick={() => onAddStorage?.(provider)}>{tx('{0} ekle', { '0': label })}</Button>)}
      </div>
      <FormGrid><MultiDestinationPicker {...picker} searchable compact={Boolean(form.job)} configuration={configuration} fieldError={Object.entries(errors).find(([field]) => field.startsWith('configuration.destinations'))?.[1]} replicaError={errors['configuration.requiredVerifiedReplicaCount']} replicationError={errors['configuration.sourceSite'] || errors['configuration.enforceThreeTwoOne']} onChange={setConfiguration} /></FormGrid>
      {addingDisk && <AddDiskDialog agentId={form.values.agentId} isWindows={form.agent?.platform === 'Windows'} onClose={() => setAddingDisk(false)} onCreated={picker.onRefresh} />}
    </Question>
  </>
}
