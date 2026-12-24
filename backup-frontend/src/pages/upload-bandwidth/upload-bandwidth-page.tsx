import { tx, useLanguage } from '@/lib/i18n'
import { useState, type ReactNode } from 'react'
import { MoreHorizontal } from 'lucide-react'
import { DataTable } from '@/components/data/data-table'
import type { Column } from '@/components/data/data-list'
import { QueryState } from '@/components/data/query-state'
import { DropdownMenuItem } from '@/components/ui/dropdown-menu'
import { Button } from '@/components/ui/button'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { DropdownMenu, DropdownMenuContent, DropdownMenuTrigger } from '@/components/ui/dropdown-menu'
import { Disclosure } from '@/components/ui/disclosure'
import { Section } from '@/components/ui/section'
import { TechnicalDetails } from '@/components/ui/technical-details'
import { useTenant } from '@/features/tenancy/use-tenant'
import { BandwidthLimitSection } from '@/features/upload-bandwidth/bandwidth-limit-section'
import { ProfileDialog } from '@/features/upload-bandwidth/profile-dialog'
import { useBandwidthProfiles, useDeleteBandwidthProfile, useUploadBandwidth } from '@/features/upload-bandwidth/hooks'
import type { BandwidthProfile } from '@/features/upload-bandwidth/types'
import { DAYS, describeSchedule } from '@/features/upload-bandwidth/schedule'
import { formatExactRate } from '@/features/upload-bandwidth/units'
import { formatTimeOnly } from '@/lib/format'
import { actionName } from '@/lib/accessible-name'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { useClientTable } from '@/features/lists/use-client-table'

function RowActions({ name, children }: { name: string; children: ReactNode }) {
  return <DropdownMenu>
    <DropdownMenuTrigger render={<Button size="icon" variant="ghost" aria-label={actionName(tx('İşlemler'), name)} />}><MoreHorizontal aria-hidden="true" className="size-4" /></DropdownMenuTrigger>
    <DropdownMenuContent align="end">{children}</DropdownMenuContent>
  </DropdownMenu>
}

export function UploadBandwidthPage() {
  useLanguage()
  const large = useLargeScreen()
  const { tenant } = useTenant()
  const limits = useUploadBandwidth()
  const profiles = useBandwidthProfiles()
  const deleteProfile = useDeleteBandwidthProfile()
  const [editingProfile, setEditingProfile] = useState<BandwidthProfile | null>(null)
  const [creatingProfile, setCreatingProfile] = useState(false)
  const [deletingProfile, setDeletingProfile] = useState<BandwidthProfile | null>(null)
  const data = limits.data
  const profileList = profiles.data ?? []
  const table = useClientTable<BandwidthProfile, 'name' | 'schedule'>({
    rows: profileList,
    searchText: profile => `${profile.name} ${describeSchedule(profile.windows).join(' ')}`,
    sortValue: (profile, key) => key === 'name' ? profile.name : describeSchedule(profile.windows).join(' ') || null,
    first: { name: 'asc', schedule: 'asc' },
    defaultSort: { key: 'name', dir: 'asc' },
  })

  const profileColumns: Column<BandwidthProfile>[] = [
    { key: 'name', header: tx('Profil'), card: 'title', wrap: true, sortable: true, render: p => p.name },
    { key: 'schedule', header: tx('Zaman penceresi'), wrap: true, sortable: true, render: p => p.windows.length === 0 ? tx("Zaman penceresi tanımlı değil.") : <>
      <ul>{describeSchedule(p.windows).map(line => <li key={line}>{line}</li>)}</ul>
      <p className="text-muted-foreground">{tx("Diğer saatlerde sınırsız.")}</p>
    </> },
    ...(large ? [{ key: 'actions', card: 'actions' as const, header: tx('İşlemler'), render: (p: BandwidthProfile) => <RowActions name={p.name}>
      <DropdownMenuItem onClick={() => setEditingProfile(p)}>{tx("Düzenle")}</DropdownMenuItem>
      <DropdownMenuItem variant="destructive" onClick={() => { deleteProfile.reset(); setDeletingProfile(p) }}>{tx("Sil")}</DropdownMenuItem>
    </RowActions> }] : []),
  ]
  const newProfile = large ? <Button size="sm" onClick={() => setCreatingProfile(true)}>{tx("Yeni profil")}</Button> : undefined
  return <div className="space-y-6">
    <p className="text-body text-muted-foreground">{tx("{0} · Yedeklerin ne kadar hızlı yükleneceğini sınırlayın. Bilgisayar ve iş sınırları ilgili sayfalarındadır.", { "0": tenant.name })}</p>
    <BandwidthLimitSection target={{ scope: 'tenant' }} name={tenant.name} />
    <QueryState isPending={profiles.isPending} error={profiles.error} onRetry={() => { void profiles.refetch() }}>
      <Section card flush title={tx("Bant genişliği profilleri")} actions={profileList.length > 0 ? newProfile : undefined}>
        <div className="space-y-4">
          <DataTable exception="few-rows-one-field" rows={table.items} columns={profileColumns} keyExtractor={p => p.id} caption={tx('Bant genişliği profilleri')}
            sort={{ key: table.sort.key, direction: table.sort.dir, first: table.first, onChange: (key, dir) => table.setSort(key as 'name' | 'schedule', dir) }}
            toolbar={{ search: { value: table.search, onChange: table.setSearch, label: tx('Profil ara'), placeholder: tx('Profil adı') }, onClear: () => table.setSearch('') }}
            pagination={{ page: table.page, pageSize: table.pageSize, totalCount: table.total, onPageChange: table.setPage, pageSizeOptions: table.pageSizes, onPageSizeChange: table.setPageSize }}
            emptyMessage={tx("Henüz profil yok. Saate göre değişen bir hız sınırı için profil oluşturun.")} emptyAction={newProfile} />
          <TechnicalDetails items={profileList.flatMap(p => [
            { label: tx("{0} · Kimlik", { "0": p.name }), value: p.id },
            { label: tx("{0} · Zaman dilimi", { "0": p.name }), value: p.timeZoneId },
            ...p.windows.map(w => ({
              label: tx("{0} · {1} {2}–{3}", { "0": p.name, "1": DAYS.find(d => d.value === w.dayOfWeek)?.label() ?? w.dayOfWeek, "2": formatTimeOnly(w.startTime), "3": formatTimeOnly(w.endTime) }),
              value: formatExactRate(w.bytesPerSecond),
            })),
          ])} />
        </div>
      </Section>
    </QueryState>
    <div className="space-y-2 text-sm text-foreground">
      <p>{tx("Tüm sabit sınırlar geçerlidir; profil bunları yalnızca düşürebilir.")}</p>
      <p>{tx("Profilde duraklatılan aktarımlar kendiliğinden devam etmez; elle devam ettirmeniz gerekir.")}</p>
      <Disclosure title={tx("Geçerli sınır")}>
        <ul className="list-disc space-y-2 pl-5">
          <li>{tx("Yedekleme işi, yedekleme bilgisayarı ve çalışma alanı için ayarlanan sabit sınırların tümü geçerlidir. Çalışma alanı sınırı, eşzamanlı yüklemelerin toplamını sınırlar.")}</li>
          <li>{tx("Bir profil (saate göre değişen sınırlar) sabit sınırları yalnızca düşürebilir; tüm sabit sınırlar geçerliliğini korur. Önce yedekleme işinin, sonra yedekleme bilgisayarının, en son çalışma alanının profili kullanılır. Profil saatleri dışında yalnızca sabit sınırlar geçerlidir.")}</li>
          <li>{tx("Sınırlanmayanlar: geri yükleme ve indirmeler, dosya doğrulama ve yedekleme bilgisayarlarının bağlantı kontrolleri.")}</li>
        </ul>
      </Disclosure>
    </div>
    <ConfirmDialog open={deletingProfile !== null} destructive onClose={() => setDeletingProfile(null)} title={tx("“{0}” profili silinsin mi?", { "0": deletingProfile?.name ?? '' })} confirmLabel={tx("Profili sil")}
      consequence={{
        what: tx("Profil silinir. Bu profili kullanan hedeflerde saate göre değişen sınır artık uygulanmaz; yalnızca sabit sınırlar geçerli olur."),
        who: tx("Bu profili kullanan çalışma alanı, yedekleme bilgisayarı ve yedekleme işleri etkilenir."),
        reversible: tx("Hayır. Profili yeniden oluşturmanız ve atamanız gerekir."),
      }}
      pending={deleteProfile.isPending} error={deleteProfile.error}
      onConfirm={() => deletingProfile && deleteProfile.mutate(deletingProfile.id, { onSuccess: () => setDeletingProfile(null) })} />
    {(editingProfile || creatingProfile) && data && <ProfileDialog profile={editingProfile} minimum={data.minimumBytesPerSecond} maximum={data.maximumBytesPerSecond} onClose={() => { setEditingProfile(null); setCreatingProfile(false) }} />}
  </div>
}
