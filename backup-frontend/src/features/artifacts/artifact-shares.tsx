import { useEffect, useRef, useState } from 'react'
import { tx, useLanguage } from '@/lib/i18n'
import { Button } from '@/components/ui/button'
import { Field } from '@/components/ui/field'
import { FormDialog } from '@/components/ui/form-dialog'
import { Notice } from '@/components/ui/notice'
import { Section } from '@/components/ui/section'
import { TextInput } from '@/components/ui/text-input'
import type { Column } from '@/components/data/data-list'
import { DataTable } from '@/components/data/data-table'
import { StatusBadge } from '@/components/ui/status-badge'
import { formatDateTime } from '@/lib/format'
import { useAuth } from '@/features/auth/use-auth'
import { accountRoleLabel } from '@/features/auth/role-label'
import { useCreateShare, useShares } from '@/features/shares/hooks'
import { canExtendShare, canManageShare, SHARE_DURATION_HOURS, type BackupShareView } from '@/features/shares/types'
import { ShareDurationSelect } from '@/features/shares/share-duration-select'
import { ShareActionDialogs } from '@/features/shares/share-dialogs'
import { useClientTable } from '@/features/lists/use-client-table'
import { ShareDownload } from '@/features/shares/share-download'
import { useLargeScreen } from '@/hooks/use-large-screen'
import type { BackupArtifact } from './types'

export function ArtifactSharesSection({
  tenantId,
  artifact,
  readOnly = false,
}: {
  tenantId: string
  artifact: BackupArtifact
  readOnly?: boolean
}) {
  useLanguage()
  const { data: rawShares, isPending } = useShares(tenantId, artifact.id)
  const shares = Array.isArray(rawShares) ? rawShares : []
  const createMutation = useCreateShare(tenantId, artifact.id)
  const [dialogOpen, setDialogOpen] = useState(false)
  const [durationHours, setDurationHours] = useState(24)
  const [reason, setReason] = useState('')
  const [notice, setNotice] = useState<string | null>(null)
  const { user } = useAuth()
  const [extendTarget, setExtendTarget] = useState<BackupShareView | null>(null)
  const [revokeTarget, setRevokeTarget] = useState<BackupShareView | null>(null)

  const [statusFilter, setStatusFilter] = useState('')
  const filteredShares = statusFilter ? shares.filter(share => share.status === statusFilter) : shares
  const large = useLargeScreen()
  const table = useClientTable<BackupShareView, 'creator' | 'expiresAt' | 'status' | 'reason'>({
    rows: filteredShares,
    searchText: share => `${share.createdByDisplayName ?? ''} ${share.createdByUserId} ${share.reason ?? ''} ${share.status}`,
    sortValue: (share, key) => key === 'creator' ? share.createdByDisplayName || share.createdByUserId : key === 'expiresAt' ? share.expiresAtUtc : key === 'status' ? share.status : share.reason,
    first: { creator: 'asc', expiresAt: 'desc', status: 'asc', reason: 'asc' },
    defaultSort: { key: 'expiresAt', dir: 'desc' },
  })
  const columns: Column<BackupShareView>[] = [
    { key: 'creator', header: tx('Oluşturan'), card: 'title', sortable: true, render: (share) => <><span className="font-medium text-foreground">{share.createdByDisplayName || share.createdByUserId}</span><span className="block text-sm text-muted-foreground"><span>{accountRoleLabel(share.createdByRole)}</span> · <span>{formatDateTime(share.createdAtUtc)}</span></span></> },
    { key: 'expiresAt', header: tx('Bitiş'), sortable: true, render: (share) => formatDateTime(share.expiresAtUtc) },
    { key: 'status', header: tx('Durum'), card: 'status', sortable: true, render: (share) => <StatusBadge domain="share" status={share.status} /> },
    { key: 'reason', header: tx('Gerekçe'), wrap: true, sortable: true, render: (share) => share.reason || '-' },
    { key: 'actions', header: tx('İşlemler'), card: 'actions', render: (share) => {
      const manage = !readOnly && canManageShare(share, user?.role)
      const download = canManageShare(share, user?.role) && user?.role === 'PlatformAdmin' && share.status === 'Active'
      if (!manage && !download) return '-'
      return <div className="flex flex-col items-stretch gap-2 max-lg:flex-row max-lg:flex-wrap max-lg:justify-end">
        {large && download && <ShareDownload share={share} />}
        {large && manage && canExtendShare(share, user?.role) && <Button size="sm" variant="outline" onClick={() => setExtendTarget(share)}>{tx('Süreyi uzat')}</Button>}
        {large && manage && <Button size="sm" variant="outline" onClick={() => setRevokeTarget(share)}>{tx('İptal et')}</Button>}
      </div>
    } },
  ]

  const hasDownloadableReplica = artifact.replicas.some(
    (r) => r.verificationState === 'Verified' && r.status === 'Available'
  )
  const canCreate = hasDownloadableReplica

  const sectionRef = useRef<HTMLDivElement>(null)
  useEffect(() => { if (!readOnly) sectionRef.current?.focus() }, [readOnly])

  function handleSubmit() {
    createMutation.mutate(
      { durationHours, reason: reason.trim() || undefined },
      {
        onSuccess: () => {
          setDialogOpen(false)
          setReason('')
          setDurationHours(24)
          setNotice(tx('Paylaşım başarıyla oluşturuldu.'))
        },
      }
    )
  }
  return (
    <div ref={sectionRef} tabIndex={-1} className="outline-none focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-ring">
    <Section
      card
      flush
      title={tx('Paylaşımlar')}
      actions={readOnly || !large ? undefined :
        <Button
          size="sm"
          disabled={!canCreate}
          onClick={() => {
            createMutation.reset()
            setDialogOpen(true)
          }}
        >
          {tx('Paylaşım oluştur')}
        </Button>
      }
    >
      <div className="space-y-4">
        {notice && <Notice tone="success">{notice}</Notice>}
        {!readOnly && !hasDownloadableReplica && (
          <Notice tone="info">
            {tx('İndirilebilir doğrulanmış bir kopya bulunmadığından paylaşım oluşturulamaz.')}
          </Notice>
        )}

        <DataTable
          rows={table.items}
          columns={columns}
          keyExtractor={(share) => share.id}
          caption={tx('Paylaşımlar')}
          sort={{ key: table.sort.key, direction: table.sort.dir, first: table.first, onChange: (key, dir) => table.setSort(key as 'creator' | 'expiresAt' | 'status' | 'reason', dir) }}
          toolbar={{ search: { value: table.search, onChange: table.setSearch, label: tx('Paylaşım ara'), placeholder: tx('Oluşturan, gerekçe veya durum') }, facets: [{ key: 'status', label: tx('Durum'), value: statusFilter, options: [{ value: '', label: tx('Tümü') }, ...[...new Set(shares.map(share => share.status))].map(value => ({ value, label: value }))], onChange: value => { setStatusFilter(value); table.setPage(1) } }], onClear: () => { table.setSearch(''); setStatusFilter('') } }}
          filtering={table.filtering || statusFilter !== ''}
          onClearFilters={table.filtering || statusFilter !== '' ? () => { table.setSearch(''); setStatusFilter('') } : undefined}
          pagination={{ page: table.page, pageSize: table.pageSize, totalCount: table.total, onPageChange: table.setPage, pageSizeOptions: table.pageSizes, onPageSizeChange: table.setPageSize, label: tx('Paylaşım sayfaları') }}
          isPending={isPending}
          emptyMessage={tx('Bu yedek dosyası için henüz paylaşım bulunmuyor.')}
        />
      </div>

      {dialogOpen && (
        <FormDialog
          title={tx('Yeni paylaşım oluştur')}
          submitLabel={tx('Paylaşım oluştur')}
          pendingLabel={tx('Oluşturuluyor…')}
          pending={createMutation.isPending}
          error={createMutation.error}
          onSubmit={handleSubmit}
          onClose={() => setDialogOpen(false)}
        >
          <Notice tone="warning" title={tx('Platform yöneticisi bu yedek dosyasını indirebilir')}>
            {tx('Seçtiğiniz süre boyunca yedeğin tamamına erişir; süre dolunca erişim kapanır. İstediğiniz zaman “İptal et” ile paylaşımı geri alabilirsiniz.')}
          </Notice>
          <ShareDurationSelect label={tx('Süre')} hint={tx('Varsayılan: 24 saat.')} hours={SHARE_DURATION_HOURS} value={durationHours} onChange={setDurationHours} />
          <Field label={tx('Gerekçe (isteğe bağlı)')}>
            {(fieldProps) => (
              <TextInput
                {...fieldProps}
                value={reason}
                onChange={(e) => setReason(e.target.value)}
                placeholder={tx('Paylaşım gerekçesini yazın')}
              />
            )}
          </Field>
        </FormDialog>
      )}
      <ShareActionDialogs
        tenantId={tenantId}
        extendTarget={extendTarget}
        revokeTarget={revokeTarget}
        onClose={() => {
          setExtendTarget(null)
          setRevokeTarget(null)
        }}
        onSuccess={(msg) => setNotice(msg)}
      />
    </Section>
    </div>

  )
}
