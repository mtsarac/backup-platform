import { useState, type Ref } from 'react'
import { QueryState } from '@/components/data/query-state'
import { Button } from '@/components/ui/button'
import { ErrorNotice } from '@/components/ui/notice'
import { Section, SettingRow } from '@/components/ui/section'
import { TechnicalDetails } from '@/components/ui/technical-details'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { tx, useLanguage } from '@/lib/i18n'
import { actionName } from '@/lib/accessible-name'
import { AssignProfileDialog } from './assign-profile-dialog'
import { LimitDialog } from './limit-dialog'
import { useBandwidthProfiles, useUploadBandwidth } from './hooks'
import type { BandwidthTarget } from './types'
import { formatBandwidth, formatExactRate } from './units'

export function useBandwidthTechnicalItems(target: BandwidthTarget) {
  return useBandwidthLimit(target, '').technical
}

function useBandwidthLimit(target: BandwidthTarget, name: string) {
  const large = useLargeScreen()
  const limits = useUploadBandwidth()
  const profiles = useBandwidthProfiles()
  const [editing, setEditing] = useState(false)
  const [assigning, setAssigning] = useState(false)
  const data = limits.data
  const entry = target.scope === 'tenant' ? data?.tenant : target.scope === 'agent' ? data?.agents?.find(item => item.agentId === target.id) : data?.jobs?.find(item => item.jobId === target.id)
  const profileName = entry?.profileId ? profiles.data?.find(profile => profile.id === entry.profileId)?.name ?? tx('Profil') : null
  const actions = large && data ? <>
    <Button variant="outline" size="sm" aria-label={actionName(tx('Düzenle'), name)} onClick={() => setEditing(true)}>{tx('Düzenle')}</Button>
    <Button variant="outline" size="sm" onClick={() => setAssigning(true)}>{tx("Profil ata")}</Button>
  </> : undefined
  const dialogs = <>
    {editing && data && <LimitDialog target={target} name={name} current={entry?.bytesPerSecond ?? null} minimum={data.minimumBytesPerSecond} maximum={data.maximumBytesPerSecond} onClose={() => setEditing(false)} />}
    {assigning && <AssignProfileDialog target={target} name={name} currentProfileId={entry?.profileId} onClose={() => setAssigning(false)} />}
  </>
  return {
    limits,
    actions,
    dialogs,
    limit: entry?.bytesPerSecond == null ? tx('Sınırsız') : formatBandwidth(entry.bytesPerSecond),
    profile: profileName === null ? null : tx('Atanan profil: {0}', { '0': profileName }),
    technical: entry?.bytesPerSecond != null ? [{ label: tx('Yükleme hızı sınırı'), value: formatExactRate(entry.bytesPerSecond) }] : [],
  }
}

export function BandwidthLimitSection({ target, name, headingRef }: { target: BandwidthTarget; name: string; headingRef?: Ref<HTMLHeadingElement> }) {
  useLanguage()
  const { limits, actions, dialogs, limit, profile, technical } = useBandwidthLimit(target, name)
  return <Section card headingRef={headingRef} title={tx('Yükleme hızı sınırı')} description={tx('Bu hedefin yükleme hızı sınırı ve bant genişliği profili.')} actions={actions}>
    <QueryState isPending={limits.isPending} error={limits.error}>
      {limits.data && <div className="space-y-2">
        <p className="text-sm text-foreground">{limit}</p>
        {profile && <p className="text-sm text-muted-foreground">{profile}</p>}
        {technical.length > 0 && <TechnicalDetails items={technical} />}
      </div>}
    </QueryState>
    {dialogs}
  </Section>
}

export function BandwidthLimitRow({ target, name }: { target: BandwidthTarget; name: string }) {
  useLanguage()
  const { limits, actions, dialogs, limit, profile } = useBandwidthLimit(target, name)
  return <SettingRow name={tx('Yükleme hızı sınırı')} action={actions} value={<>
    {limits.error ? <ErrorNotice error={limits.error} /> : !limits.data ? tx('Yükleniyor') : profile ? `${limit} · ${profile}` : limit}
    {dialogs}
  </>} />
}
