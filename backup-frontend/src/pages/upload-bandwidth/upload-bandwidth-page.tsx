import { tx, useLanguage } from '@/lib/i18n'
import { useState, type ReactNode } from 'react'
import { MoreHorizontal } from 'lucide-react'
import { DataTable } from '@/components/data/data-table'
import type { Column } from '@/components/data/data-list'
import { QueryState } from '@/components/data/query-state'
import { DropdownMenuItem } from '@/components/ui/dropdown-menu'
import { RelativeTime } from '@/components/data/relative-time'
import { Button } from '@/components/ui/button'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { DropdownMenu, DropdownMenuContent, DropdownMenuTrigger } from '@/components/ui/dropdown-menu'
import { Disclosure } from '@/components/ui/disclosure'
import { Section } from '@/components/ui/section'
import { Tabs } from '@/components/ui/tabs'
import { TechnicalDetails } from '@/components/ui/technical-details'
import { useAgents } from '@/features/agents/hooks'
import type { Agent } from '@/features/agents/types'
import { useBackupJobs } from '@/features/backup-jobs/hooks'
import type { BackupJob } from '@/features/backup-jobs/types'
import { compareDate, compareNumber, compareText } from '@/features/lists/compare'
import { ListToolbar } from '@/features/lists/list-toolbar'
import { useClientList } from '@/features/lists/use-client-list'
import { useUrlParams, oneOf } from '@/features/lists/url-params'
import { sortProps, useListState } from '@/features/lists/use-list-state'
import { useTenant } from '@/features/tenancy/use-tenant'
import { AssignProfileDialog } from '@/features/upload-bandwidth/assign-profile-dialog'
import { LimitDialog } from '@/features/upload-bandwidth/limit-dialog'
import { ProfileDialog } from '@/features/upload-bandwidth/profile-dialog'
import { useBandwidthProfiles, useDeleteBandwidthProfile, useUploadBandwidth } from '@/features/upload-bandwidth/hooks'
import type { BandwidthProfile, BandwidthTarget } from '@/features/upload-bandwidth/types'
import { DAYS, describeSchedule } from '@/features/upload-bandwidth/schedule'
import { formatBandwidth, formatExactRate } from '@/features/upload-bandwidth/units'
import { actionName } from '@/lib/accessible-name'
import { useLargeScreen } from '@/hooks/use-large-screen'

const tabs = ['tenant', 'agents', 'jobs', 'profiles'] as const
type Tab = typeof tabs[number]

const listConfig = {
  search: true,
  sort: { first: { name: 'asc', agent: 'asc', limit: 'asc', profile: 'asc', created: 'desc' }, default: { key: 'created', dir: 'desc' } },
} as const
// Each tab's list keeps its own search, sort and page in the URL, so switching tabs never carries one over to the other.
const agentListConfig = { ...listConfig, paramPrefix: 'agents-', pageKey: 'agents-page' } as const
const jobListConfig = { ...listConfig, paramPrefix: 'jobs-', pageKey: 'jobs-page' } as const

interface Editing { target: BandwidthTarget; name: string; current: number | null }

function Limit({ value }: { value: number | null | undefined }) {
  useLanguage()
  return value == null ? <span className="text-muted-foreground">{tx("Limitsiz")}</span> : <span>{formatBandwidth(value)}</span>
}

/** Exact values belong to the technical details; a target without a limit has none. */
const exactLimit = (label: string, value: number | null | undefined) => value == null ? [] : [{ label, value: formatExactRate(value) }]

function RowActions({ name, children }: { name: string; children: ReactNode }) {
  return <DropdownMenu>
    <DropdownMenuTrigger render={<Button size="icon" variant="ghost" aria-label={actionName(tx('İşlemler'), name)} />}>
      <MoreHorizontal aria-hidden="true" className="size-4" />
    </DropdownMenuTrigger>
    <DropdownMenuContent>{children}</DropdownMenuContent>
  </DropdownMenu>
}

export function UploadBandwidthPage() {
  useLanguage()
  const large = useLargeScreen()
  const { tenant, tenantId } = useTenant()
  const limits = useUploadBandwidth()
  const agents = useAgents(tenantId)
  const jobs = useBackupJobs()
  const profiles = useBandwidthProfiles()
  const deleteProfile = useDeleteBandwidthProfile()
  const [editing, setEditing] = useState<Editing | null>(null)
  const [assigning, setAssigning] = useState<{ target: BandwidthTarget; name: string; currentProfileId?: string | null } | null>(null)
  const [editingProfile, setEditingProfile] = useState<BandwidthProfile | null | 'new'>(null)
  const [deletingProfile, setDeletingProfile] = useState<BandwidthProfile | null>(null)
  const { get, update } = useUrlParams()
  const tab = oneOf(get('tab'), tabs) ?? 'tenant'
  const setTab = (next: Tab) => update({ tab: next === 'tenant' ? '' : next })
  const data = limits.data
  const profileList = profiles.data ?? []
  const profileMap = new Map(profileList.map(p => [p.id, p.name]))
  const agentProfiles = new Map(data?.agents.map(item => [item.agentId, item.profileId]))
  const jobProfiles = new Map(data?.jobs.map(item => [item.jobId, item.profileId]))
  const agentLimits = new Map(data?.agents.map(item => [item.agentId, item.bytesPerSecond]))
  const jobLimits = new Map(data?.jobs.map(item => [item.jobId, item.bytesPerSecond]))
  const agentState = useListState<Record<never, never>, keyof typeof listConfig.sort.first>(agentListConfig)
  const jobState = useListState<Record<never, never>, keyof typeof listConfig.sort.first>(jobListConfig)
  const profileName = (id: string | null | undefined) => id ? profileMap.get(id) ?? tx('Atandı') : null
  const agentList = useClientList(agents.data ?? [], agentState, {
    searchText: agent => agent.hostName || agent.agentId,
    comparators: {
      name: (a, b) => compareText(a.hostName || a.agentId, b.hostName || b.agentId),
      agent: (a, b) => compareText(a.hostName || a.agentId, b.hostName || b.agentId),
      limit: (a, b) => compareNumber(agentLimits.get(a.agentId), agentLimits.get(b.agentId)),
      profile: (a, b) => compareText(profileName(agentProfiles.get(a.agentId)), profileName(agentProfiles.get(b.agentId))),
      created: (a, b) => compareDate(a.enrolledAt, b.enrolledAt),
    },
    tieBreak: (a, b) => compareText(a.hostName || a.agentId, b.hostName || b.agentId) || compareText(a.agentId, b.agentId),
    pageSize: agentState.pageSize,
  })
  const jobList = useClientList(jobs.data ?? [], jobState, {
    searchText: job => `${job.name} ${job.agentName ?? ''}`,
    comparators: {
      name: (a, b) => compareText(a.name, b.name),
      agent: (a, b) => compareText(a.agentName, b.agentName),
      limit: (a, b) => compareNumber(jobLimits.get(a.id), jobLimits.get(b.id)),
      profile: (a, b) => compareText(profileName(jobProfiles.get(a.id)), profileName(jobProfiles.get(b.id))),
      created: (a, b) => compareDate(a.createdAt, b.createdAt),
    },
    tieBreak: (a, b) => compareText(a.name, b.name) || compareText(a.id, b.id),
    pageSize: jobState.pageSize,
  })
  const editLimit = (target: BandwidthTarget, name: string, current: number | null | undefined) => setEditing({ target, name, current: current ?? null })
  const agentColumns: Column<Agent>[] = [
    { key: 'name', header: tx('Yedekleme bilgisayarı'), sortable: true, wrap: true, render: agent => agent.hostName || agent.agentId },
    { key: 'limit', header: tx('Hız sınırı'), sortable: true, wrap: true, render: agent => <Limit value={agentLimits.get(agent.agentId)} /> },
    { key: 'profile', header: tx('Bant genişliği profili'), sortable: true, wrap: true, render: agent => agentProfiles.get(agent.agentId) ? profileMap.get(agentProfiles.get(agent.agentId)!) ?? tx('Atandı') : <span className="text-muted-foreground">-</span> },
    { key: 'created', header: tx('Kayıt tarihi'), sortable: true, render: agent => <RelativeTime value={agent.enrolledAt} /> },
    ...(large ? [{ key: 'actions', card: 'actions' as const, header: tx('İşlemler'), render: (agent: Agent) => {
      const name = agent.hostName || agent.agentId
      return <RowActions name={name}>
        <DropdownMenuItem onClick={() => editLimit({ scope: 'agent', id: agent.agentId }, name, agentLimits.get(agent.agentId))}>{tx("Düzenle")}</DropdownMenuItem>
        <DropdownMenuItem onClick={() => setAssigning({ target: { scope: 'agent', id: agent.agentId }, name, currentProfileId: agentProfiles.get(agent.agentId) })}>{tx("Profil ata")}</DropdownMenuItem>
      </RowActions>
    } }] : []),
  ]
  const jobColumns: Column<BackupJob>[] = [
    { key: 'name', header: tx('Yedekleme işi'), sortable: true, wrap: true, render: job => job.name },
    { key: 'agent', header: tx('Yedekleme bilgisayarı'), sortable: true, wrap: true, render: job => job.agentName || '-' },
    { key: 'limit', header: tx('Hız sınırı'), sortable: true, wrap: true, render: job => <Limit value={jobLimits.get(job.id)} /> },
    { key: 'profile', header: tx('Bant genişliği profili'), sortable: true, wrap: true, render: job => jobProfiles.get(job.id) ? profileMap.get(jobProfiles.get(job.id)!) ?? tx('Atandı') : <span className="text-muted-foreground">-</span> },
    { key: 'created', header: tx('Oluşturulma'), sortable: true, render: job => <RelativeTime value={job.createdAt} /> },
    ...(large ? [{ key: 'actions', card: 'actions' as const, header: tx('İşlemler'), render: (job: BackupJob) => <RowActions name={job.name}>
      <DropdownMenuItem onClick={() => editLimit({ scope: 'job', id: job.id }, job.name, jobLimits.get(job.id))}>{tx("Düzenle")}</DropdownMenuItem>
      <DropdownMenuItem onClick={() => setAssigning({ target: { scope: 'job', id: job.id }, name: job.name, currentProfileId: jobProfiles.get(job.id) })}>{tx("Profil ata")}</DropdownMenuItem>
    </RowActions> }] : []),
  ]
  const profileColumns: Column<BandwidthProfile>[] = [
    { key: 'name', header: tx('Profil'), card: 'title', wrap: true, render: p => p.name },
    { key: 'schedule', header: tx('Zaman penceresi'), wrap: true, render: p => p.windows.length === 0 ? tx("Zaman penceresi tanımlı değil.") : <>
      <ul>{describeSchedule(p.windows).map(line => <li key={line}>{line}</li>)}</ul>
      <p className="text-muted-foreground">{tx("Diğer saatlerde sınırsız.")}</p>
    </> },
    ...(large ? [{ key: 'actions', card: 'actions' as const, header: tx('İşlemler'), render: (p: BandwidthProfile) => <RowActions name={p.name}>
      <DropdownMenuItem onClick={() => setEditingProfile(p)}>{tx("Düzenle")}</DropdownMenuItem>
      <DropdownMenuItem variant="destructive" onClick={() => { deleteProfile.reset(); setDeletingProfile(p) }}>{tx("Sil")}</DropdownMenuItem>
    </RowActions> }] : []),
  ]
  const newProfile = large ? <Button size="sm" onClick={() => setEditingProfile('new')}>{tx("Yeni profil")}</Button> : undefined
  return <div className="space-y-6">
    <p className="text-body text-muted-foreground">{tx("{0} · Yedeklerin ne kadar hızlı yükleneceğini sınırlayın.", { "0": tenant.name })}</p>
    <Tabs label={tx("Hız sınırı kapsamı")} idPrefix="bandwidth" value={tab} onChange={setTab} items={[{ value: 'tenant', label: tx('Çalışma alanı') }, { value: 'agents', label: tx('Yedekleme bilgisayarları') }, { value: 'jobs', label: tx('Yedekleme işleri') }, { value: 'profiles', label: tx('Profiller') }]} />
    <div role="tabpanel" id={`bandwidth-panel-${tab}`} aria-labelledby={`bandwidth-tab-${tab}`}>
      <QueryState isPending={limits.isPending} error={limits.error}>
        {tab === 'tenant' && <div className="space-y-4">
          <Section title={tx("Çalışma alanı sınırı")} description={tx("Çalışma alanındaki tüm yüklemelerin toplamı için üst sınır.")} actions={
            large ? <>
              <Button variant="outline" size="sm" aria-label={actionName(tx("Düzenle"), tenant.name)} onClick={() => editLimit({ scope: 'tenant' }, tenant.name, data?.tenant.bytesPerSecond)}>{tx("Düzenle")}</Button>
              <Button variant="outline" size="sm" onClick={() => setAssigning({ target: { scope: 'tenant' }, name: tenant.name, currentProfileId: data?.tenant.profileId })}>{tx("Profil ata")}</Button>
            </> : undefined
          }>
            <div className="space-y-2">
              <p className="text-xl font-semibold text-foreground" data-testid="tenant-limit"><Limit value={data?.tenant.bytesPerSecond} /></p>
              <p className="text-sm text-muted-foreground">{tx("Atanan profil: {0}", { "0": data?.tenant.profileId ? (profileMap.get(data.tenant.profileId) ?? tx("Profil")) : tx("Yok") })}</p>
            </div>
          </Section>
          <TechnicalDetails items={exactLimit(tx("Çalışma alanı sınırı"), data?.tenant.bytesPerSecond)} />
        </div>}
        {tab === 'agents' && <QueryState isPending={agents.isPending} error={agents.error}>
          <Section title={tx("Yedekleme bilgisayarı sınırları")}>
            <div className="space-y-4">
              <ListToolbar state={agentState} label={tx('Bilgisayar filtreleri')} total={agentList.total} search={{ label: tx('Yedekleme bilgisayarı ara'), placeholder: tx('Bilgisayar adı') }} />
              <DataTable rows={agentList.rows} columns={agentColumns} keyExtractor={agent => agent.agentId} caption={tx('Yedekleme bilgisayarı sınırları')} sort={sortProps(agentState)} emptyMessage={tx("Yedekleme bilgisayarı bulunamadı.")} onClearFilters={agentState.filtering ? agentState.clear : undefined}
                pagination={{ page: agentList.page, pageSize: agentState.pageSize, totalCount: agentList.total, onPageChange: agentState.setPage }} />
              <TechnicalDetails items={(agents.data ?? []).flatMap(agent => exactLimit(agent.hostName || agent.agentId, agentLimits.get(agent.agentId)))} />
            </div>
          </Section>
        </QueryState>}
        {tab === 'jobs' && <QueryState isPending={jobs.isPending} error={jobs.error}>
          <Section title={tx("Yedekleme işi sınırları")}>
            <div className="space-y-4">
              <ListToolbar state={jobState} label={tx('İş filtreleri')} total={jobList.total} search={{ label: tx('Yedekleme işi ara'), placeholder: tx('İş veya bilgisayar adı') }} />
              <DataTable rows={jobList.rows} columns={jobColumns} keyExtractor={job => job.id} caption={tx('Yedekleme işi sınırları')} sort={sortProps(jobState)} emptyMessage={tx("Yedekleme işi bulunamadı.")} onClearFilters={jobState.filtering ? jobState.clear : undefined}
                pagination={{ page: jobList.page, pageSize: jobState.pageSize, totalCount: jobList.total, onPageChange: jobState.setPage }} />
              <TechnicalDetails items={(jobs.data ?? []).flatMap(job => exactLimit(job.name, jobLimits.get(job.id)))} />
            </div>
          </Section>
        </QueryState>}
        {tab === 'profiles' && <QueryState isPending={profiles.isPending} error={profiles.error}>
          <Section title={tx("Bant genişliği profilleri")} actions={profileList.length > 0 ? newProfile : undefined}>
            <div className="space-y-4">
              <DataTable rows={profileList} columns={profileColumns} keyExtractor={p => p.id} caption={tx('Bant genişliği profilleri')}
                emptyMessage={tx("Henüz profil yok. Saate göre değişen bir hız sınırı için profil oluşturun.")} emptyAction={newProfile} />
              <TechnicalDetails items={profileList.flatMap(p => [
                { label: tx("{0} · Kimlik", { "0": p.name }), value: p.id },
                { label: tx("{0} · Zaman dilimi", { "0": p.name }), value: p.timeZoneId },
                ...p.windows.map(w => ({
                  label: tx("{0} · {1} {2}–{3}", { "0": p.name, "1": DAYS.find(d => d.value === w.dayOfWeek)?.label() ?? w.dayOfWeek, "2": w.startTime.slice(0, 5), "3": w.endTime.slice(0, 5) }),
                  value: formatExactRate(w.bytesPerSecond),
                })),
              ])} />
            </div>
          </Section>
        </QueryState>}
      </QueryState>
    </div>
    <div className="space-y-2 text-sm text-foreground">
      <p>{tx("Tüm sabit sınırlar geçerlidir; profil bunları yalnızca düşürebilir.")}</p>
      <p>{tx("Profilde duraklatılan aktarımlar kendiliğinden devam etmez; elle devam ettirmeniz gerekir.")}</p>
      <Disclosure title={tx("Hangi sınır geçerli?")}>
        <ul className="list-disc space-y-2 pl-5">
          <li>{tx("Yedekleme işi, yedekleme bilgisayarı ve çalışma alanı için ayarlanan sabit sınırların tümü geçerlidir. Çalışma alanı sınırı, eşzamanlı yüklemelerin toplamını sınırlar.")}</li>
          <li>{tx("Bir profil (saate göre değişen sınırlar) sabit sınırları yalnızca düşürebilir; tüm sabit sınırlar geçerliliğini korur. Önce yedekleme işinin, sonra yedekleme bilgisayarının, en son çalışma alanının profili kullanılır. Profil saatleri dışında yalnızca sabit sınırlar geçerlidir.")}</li>
          <li>{tx("Sınırlanmayanlar: geri yükleme ve indirmeler, dosya doğrulama ve yedekleme bilgisayarlarının bağlantı kontrolleri.")}</li>
        </ul>
      </Disclosure>
    </div>
    {editing && data && <LimitDialog {...editing} minimum={data.minimumBytesPerSecond} maximum={data.maximumBytesPerSecond} onClose={() => setEditing(null)} />}
    {assigning && <AssignProfileDialog {...assigning} onClose={() => setAssigning(null)} />}
    <ConfirmDialog open={deletingProfile !== null} destructive onClose={() => setDeletingProfile(null)} title={tx("“{0}” profili silinsin mi?", { "0": deletingProfile?.name ?? '' })} confirmLabel={tx("Profili sil")}
      consequence={{
        what: tx("Profil silinir. Bu profili kullanan hedeflerde saate göre değişen sınır artık uygulanmaz; yalnızca sabit sınırlar geçerli olur."),
        who: tx("Bu profili kullanan çalışma alanı, yedekleme bilgisayarı ve yedekleme işleri etkilenir."),
        reversible: tx("Hayır. Profili yeniden oluşturmanız ve atamanız gerekir."),
      }}
      pending={deleteProfile.isPending} error={deleteProfile.error}
      onConfirm={() => deletingProfile && deleteProfile.mutate(deletingProfile.id, { onSuccess: () => setDeletingProfile(null) })} />
    {editingProfile && data && <ProfileDialog profile={editingProfile === 'new' ? null : editingProfile} minimum={data.minimumBytesPerSecond} maximum={data.maximumBytesPerSecond} onClose={() => setEditingProfile(null)} />}
  </div>
}
