import { useState, type Ref } from 'react'
import { QueryState } from '@/components/data/query-state'
import { Button } from '@/components/ui/button'
import { Section } from '@/components/ui/section'
import { TechnicalDetails } from '@/components/ui/technical-details'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { tx, useLanguage } from '@/lib/i18n'
import { actionName } from '@/lib/accessible-name'
import { AssignProfileDialog } from './assign-profile-dialog'
import { LimitDialog } from './limit-dialog'
import { useBandwidthProfiles, useUploadBandwidth } from './hooks'
import type { BandwidthTarget } from './types'
import { formatBandwidth, formatExactRate } from './units'

export function BandwidthLimitSection({ target, name, headingRef }: { target: BandwidthTarget; name: string; headingRef?: Ref<HTMLHeadingElement> }) {
  useLanguage()
  const large = useLargeScreen()
  const limits = useUploadBandwidth()
  const profiles = useBandwidthProfiles()
  const [editing, setEditing] = useState(false)
  const [assigning, setAssigning] = useState(false)
  const data = limits.data
  const entry = target.scope === 'tenant' ? data?.tenant : target.scope === 'agent' ? data?.agents?.find(item => item.agentId === target.id) : data?.jobs?.find(item => item.jobId === target.id)
  const profileName = entry?.profileId ? profiles.data?.find(profile => profile.id === entry.profileId)?.name ?? tx('Profil') : tx('Yok')
  return <Section card headingRef={headingRef} title={tx('Yükleme hızı sınırı')} description={tx('Bu hedefin yükleme hızı sınırı ve bant genişliği profili.')} actions={large && data ? <>
    <Button variant="outline" size="sm" aria-label={actionName(tx('Düzenle'), name)} onClick={() => setEditing(true)}>{tx('Düzenle')}</Button>
    <Button variant="outline" size="sm" onClick={() => setAssigning(true)}>{tx("Profil ata")}</Button>
  </> : undefined}>
    <QueryState isPending={limits.isPending} error={limits.error}>
      {data && <div className="space-y-2">
        <p className="text-sm text-foreground">{entry?.bytesPerSecond == null ? tx('Sınırsız') : formatBandwidth(entry.bytesPerSecond)}</p>
        <p className="text-sm text-muted-foreground">{tx('Atanan profil: {0}', { '0': profileName })}</p>
        {entry?.bytesPerSecond != null && <TechnicalDetails items={[{ label: tx('Yükleme hızı sınırı'), value: formatExactRate(entry.bytesPerSecond) }]} />}
      </div>}
    </QueryState>
    {editing && data && <LimitDialog target={target} name={name} current={entry?.bytesPerSecond ?? null} minimum={data.minimumBytesPerSecond} maximum={data.maximumBytesPerSecond} onClose={() => setEditing(false)} />}
    {assigning && <AssignProfileDialog target={target} name={name} currentProfileId={entry?.profileId} onClose={() => setAssigning(false)} />}
  </Section>
}
