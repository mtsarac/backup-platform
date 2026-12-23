import { useState } from 'react'
import { tx, useLanguage } from '@/lib/i18n'
import { Button } from '@/components/ui/button'
import { FormGrid, Question } from '@/features/backup-jobs/job-form-fields'
import { MultiDestinationPicker } from '@/features/storage-connections/multi-destination-picker'
import { addedDestinations } from '@/features/storage-connections/job-connection-picker-utils'
import { AddDiskDialog } from '@/features/local-disks/add-disk-dialog'
import { StorageConnectionDialog } from '@/features/backup-jobs/storage-connection-dialog'
import type { JobFormState } from '@/features/backup-jobs/use-job-form'

const addableProviders = [['google-drive', 'Google Drive'], ['sftp', 'SFTP'], ['s3', 'S3']] as const

export function StorageStep({ form }: { form: JobFormState }) {
  useLanguage()
  const { errors, setConfiguration, picker } = form
  const { configuration } = form.values
  const [addingDisk, setAddingDisk] = useState(false)
  const [addingProvider, setAddingProvider] = useState<string | null>(null)
  function addDestination(providerType: string, connectionId: string) {
    const next = addedDestinations(configuration.destinations, picker.providers.find(item => item.providerType === providerType), providerType, connectionId, true)
    if (next) setConfiguration({ ...configuration, destinations: next })
  }

  return <>
    <Question compact={Boolean(form.job)} title={form.job ? tx("Hedef") : tx("Yedek nereye yazılsın?")} why={tx("Yedeğin güvenle saklanacağı yeri seçmeniz gerekir; seçmezseniz varsayılan depolama kullanılır.")}>
      <div role="group" aria-label={tx('Yeni depolama hedefi ekle')} className="mb-4 flex flex-wrap gap-2">
        <Button type="button" variant="outline" size="sm" disabled={!form.values.agentId} onClick={() => setAddingDisk(true)}>{tx('Yerel disk ekle')}</Button>
        {addableProviders.map(([provider, label]) => <Button key={provider} type="button" variant="outline" size="sm" onClick={() => setAddingProvider(provider)}>{tx('{0} ekle', { '0': label })}</Button>)}
      </div>
      <FormGrid><MultiDestinationPicker {...picker} searchable compact={Boolean(form.job)} configuration={configuration} fieldError={Object.entries(errors).find(([field]) => field.startsWith('configuration.destinations'))?.[1]} replicaError={errors['configuration.requiredVerifiedReplicaCount']} replicationError={errors['configuration.sourceSite'] || errors['configuration.enforceThreeTwoOne']} onChange={setConfiguration} /></FormGrid>
      {addingDisk && <AddDiskDialog agentId={form.values.agentId} isWindows={form.agent?.platform === 'Windows'} onClose={() => setAddingDisk(false)} onCreated={disk => { addDestination('local', disk.id); picker.onRefresh() }} />}
      {addingProvider && <StorageConnectionDialog providerType={addingProvider} onClose={() => setAddingProvider(null)} onCreated={connection => { addDestination(connection.providerType, connection.id); picker.onRefresh(); setAddingProvider(null) }} />}
    </Question>
  </>
}
