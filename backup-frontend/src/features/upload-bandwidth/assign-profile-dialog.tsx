import { tx, useLanguage } from '@/lib/i18n'
import { useState } from 'react'
import { Field } from '@/components/ui/field'
import { FormDialog } from '@/components/ui/form-dialog'
import { useAssignBandwidthProfile, useBandwidthProfiles } from './hooks'
import type { BandwidthTarget } from './types'
import { Select } from '@/components/ui/text-input'

export function AssignProfileDialog({ target, name, currentProfileId, onClose }: {
  target: BandwidthTarget; name: string; currentProfileId?: string | null; onClose: () => void
}) {
  useLanguage()
  const profiles = useBandwidthProfiles()
  const [selectedProfileId, setSelectedProfileId] = useState<string>(currentProfileId ?? '')
  const [opened] = useState(currentProfileId ?? null)
  const assign = useAssignBandwidthProfile()

  function submit() {
    assign.mutate({ target, profileId: selectedProfileId ? selectedProfileId : null, was: opened }, { onSuccess: onClose })
  }

  return (
    <FormDialog
      title={tx("Profil ata: {0}", { "0": name })}
      description={tx("Bu hedefe zaman pencereli bir hız profili atayın veya atamayı kaldırın.")}
      submitLabel={tx("Kaydet")}
      pendingLabel={tx("Kaydediliyor…")}
      pending={assign.isPending}
      error={assign.error}
      onSubmit={submit}
      onClose={onClose}
    >
      <Field label={tx("Bant genişliği profili")}>
        {control => (
          <Select {...control} value={selectedProfileId} onChange={e => setSelectedProfileId(e.target.value)}>
            <option value="">{tx("Profil Yok (Yalnızca Statik Limit / Limitsiz)")}</option>
            {(profiles.data ?? []).map(p => (
              <option key={p.id} value={p.id}>{p.name}</option>
            ))}
          </Select>
        )}
      </Field>
    </FormDialog>
  )
}
