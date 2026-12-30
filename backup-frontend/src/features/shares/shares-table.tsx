import type { Column } from '@/components/data/data-list'
import { useState, useContext, type ReactNode } from 'react'
import { Link } from 'react-router-dom'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { DataTable, type DataTableFacet } from '@/components/data/data-table'
import { MoreHorizontal } from 'lucide-react'
import { actionName } from '@/lib/accessible-name'
import { Button } from '@/components/ui/button'
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuTrigger } from '@/components/ui/dropdown-menu'
import { StatusBadge } from '@/components/ui/status-badge'
import { linkClass, rowLinkClass } from '@/components/ui/form-styles'
import { Notice } from '@/components/ui/notice'
import { compareDate, compareText } from '@/features/lists/compare'
import { useClientList } from '@/features/lists/use-client-list'
import { sortProps, useListState } from '@/features/lists/use-list-state'
import { accountRoleLabel } from '@/features/auth/role-label'
import { useAuth } from '@/features/auth/use-auth'
import { TenantContext } from '@/features/tenancy/tenant-context'
import { formatDateTime } from '@/lib/format'
import { tx, useLanguage } from '@/lib/i18n'
import { ShareDownload } from './share-download'
import { ShareActionDialogs } from './share-dialogs'
import { canExtendShare, canManageShare, type BackupShareView } from './types'
import { ArtifactRunLink } from '@/features/artifacts/artifact-run-link'

const sort = { first: { tenant: 'asc', artifact: 'asc', creator: 'asc', createdAt: 'desc', expiresAt: 'desc', status: 'asc', reason: 'asc' }, default: { key: 'createdAt', dir: 'desc' } } as const

function listConfig(local: boolean) {
  return {
    search: true,
    filters: { status: ['Active', 'Expired', 'Revoked'], tenantId: 'text' },
    sort: local ? { first: sort.first, default: { key: 'expiresAt', dir: 'desc' } } as const : sort,
    local,
  } as const
}

const comparators = {
  tenant: (a: BackupShareView, b: BackupShareView) => compareText(a.tenantName || a.tenantId, b.tenantName || b.tenantId),
  artifact: (a: BackupShareView, b: BackupShareView) => compareText(a.artifactName || tx('Yedek dosyası'), b.artifactName || tx('Yedek dosyası')),
  creator: (a: BackupShareView, b: BackupShareView) => compareText(a.createdByDisplayName || a.createdByUserId, b.createdByDisplayName || b.createdByUserId),
  createdAt: (a: BackupShareView, b: BackupShareView) => compareDate(a.createdAtUtc, b.createdAtUtc),
  expiresAt: (a: BackupShareView, b: BackupShareView) => compareDate(a.expiresAtUtc, b.expiresAtUtc),
  status: (a: BackupShareView, b: BackupShareView) => compareText(a.status, b.status),
  reason: (a: BackupShareView, b: BackupShareView) => compareText(a.reason, b.reason),
}

export interface SharesTableProps {
  shares: BackupShareView[]
  showTenant?: boolean
  showArtifact?: boolean
  local?: boolean
  readOnly?: boolean
  notice?: string | null
  onNotice?: (message: string) => void
  emptyMessage?: string
  emptyAction?: ReactNode
  caption?: string
  tenantFilter?: ReactNode
  isPending?: boolean
  error?: unknown
  onRetry?: () => void
}

export function SharesTable({
  shares,
  showTenant = false,
  showArtifact = true,
  local = false,
  readOnly = false,
  notice,
  onNotice,
  emptyMessage,
  emptyAction,
  caption,
  tenantFilter,
  isPending,
  error,
  onRetry,
}: SharesTableProps) {
  useLanguage()
  const large = useLargeScreen()
  const { user } = useAuth()
  const tenantContext = useContext(TenantContext)
  const state = useListState(listConfig(local))
  const list = useClientList(shares, state, {
    searchText: share => `${share.artifactName ?? ''} ${share.createdByDisplayName || share.createdByUserId} ${accountRoleLabel(share.createdByRole)} ${share.reason ?? ''} ${showTenant ? share.tenantName || share.tenantId : ''}`,
    filters: { status: (share, value) => share.status === value },
    comparators,
    pageSize: state.pageSize,
  })

  const [extendTarget, setExtendTarget] = useState<BackupShareView | null>(null)
  const [revokeTarget, setRevokeTarget] = useState<BackupShareView | null>(null)
  const [localNotice, setLocalNotice] = useState<string | null>(null)
  const shownNotice = onNotice ? notice : localNotice

  const columns: Column<BackupShareView>[] = [
    ...(showArtifact ? [{
      key: 'artifact',
      header: tx('Yedek dosyası'),
      sortable: true,
      card: 'title' as const,
      render: (share: BackupShareView) => (
        <>
          <span className="block">
            <ArtifactRunLink className={`${linkClass} ${rowLinkClass}`} tenantId={share.tenantId} artifactId={share.artifactId}>
              {share.artifactName || tx('Yedek dosyası')}
            </ArtifactRunLink>
          </span>
          {showTenant && (
            <span className="block text-sm">
              <Link className={`${linkClass} ${rowLinkClass}`} to={`/platform/tenants/${share.tenantId}`}>
                {share.tenantName || share.tenantId}
              </Link>
            </span>
          )}
        </>
      ),
    }] : []),
    {
      key: 'creator',
      header: tx('Oluşturan'),
      sortable: true,
      wrap: true,
      ...(showArtifact ? {} : { card: 'title' as const }),
      render: (share: BackupShareView) => (
        <>
          {share.createdByDisplayName || share.createdByUserId}
          <span className="block text-sm text-muted-foreground"><span>{accountRoleLabel(share.createdByRole)}</span>{(large || !showArtifact) && <> · <span>{formatDateTime(share.createdAtUtc)}</span></>}</span>
        </>
      ),
    },
    ...(large ? [] : [{
      key: 'createdAt',
      header: tx('Oluşturulma'),
      sortable: true,
      card: 'hidden' as const,
      render: (share: BackupShareView) => formatDateTime(share.createdAtUtc),
    }]),
    {
      key: 'expiresAt',
      header: tx('Bitiş'),
      sortable: true,
      render: (share: BackupShareView) => formatDateTime(share.expiresAtUtc),
    },
    {
      key: 'status',
      header: tx('Durum'),
      sortable: true,
      card: 'status' as const,
      render: (share: BackupShareView) => <StatusBadge domain="share" status={share.status} />,
    },
    {
      key: 'reason',
      header: tx('Gerekçe'),
      sortable: true,
      wrap: true,
      render: (share: BackupShareView) => share.reason || '-',
    },
    ...(large ? [{
      key: 'actions',
      card: 'actions' as const,
      header: tx('İşlemler'),
      width: 'w-40',
      render: (share: BackupShareView) => {
        const canManage = !readOnly && canManageShare(share, user?.role)
        const canExtend = canManage && canExtendShare(share, user?.role)
        const canDownload = user?.role === 'PlatformAdmin' && share.status === 'Active'
        if (!canManage && !canDownload) {
          return '-'
        }
        return (
          <div className="flex items-start gap-2 max-lg:flex-wrap">
            {canDownload && (
              <ShareDownload share={share} />
            )}
            {canManage && (
              <DropdownMenu>
                <DropdownMenuTrigger render={<Button size="icon" variant="ghost" aria-label={actionName(tx('İşlemler'), share.artifactName || tx('Yedek dosyası'))} />}>
                  <MoreHorizontal aria-hidden="true" className="size-4" />
                </DropdownMenuTrigger>
                <DropdownMenuContent>
                  {canExtend && <DropdownMenuItem onClick={() => setExtendTarget(share)}>{tx('Süreyi uzat')}</DropdownMenuItem>}
                  <DropdownMenuItem variant="destructive" onClick={() => setRevokeTarget(share)}>{tx('İptal et')}</DropdownMenuItem>
                </DropdownMenuContent>
              </DropdownMenu>
            )}
          </div>
        )
      },
    }] : []),
  ]

  const statusNames: Record<string, string> = { all: tx('Tümü'), Active: tx('Aktif'), Expired: tx('Süresi doldu'), Revoked: tx('İptal edildi') }
  const statusFacet: DataTableFacet = {
    key: 'status', label: tx('Durum'), value: state.filters.status,
    onChange: value => state.setFilter('status', value === 'all' ? '' : value),
    options: Object.entries(statusNames).map(([value, label]) => ({ value, label, count: value === 'all' ? shares.length : shares.filter(share => share.status === value).length })),
  }
  const showToolbar = !isPending && !error && (shares.length > 0 || state.filtering || Boolean(tenantFilter))
  return (
    <div className="space-y-4">
      {shownNotice && <Notice tone="success">{shownNotice}</Notice>}
      <DataTable
        rows={list.rows}
        columns={columns}
        keyExtractor={(share) => share.id}
        toolbar={showToolbar ? { search: { value: state.search, onChange: state.setSearch, label: tx('Paylaşım ara'), placeholder: tx('Yedek dosyası, oluşturan veya gerekçe') }, facets: [statusFacet], extra: tenantFilter, active: state.filtering, onClear: state.clear } : undefined}
        caption={caption || tx('Paylaşımlar')}
        sort={sortProps(state)}
        isPending={isPending}
        error={error}
        onRetry={onRetry}
        emptyMessage={shares.length === 0 ? emptyMessage || tx('Henüz paylaşım yapılmamış.') : tx('Seçilen filtrelere uygun paylaşım bulunamadı.')}
        emptyAction={shares.length === 0 ? emptyAction : undefined}
        onClearFilters={state.filtering ? state.clear : undefined}
        pagination={{ page: list.page, pageSize: state.pageSize, totalCount: list.total, onPageChange: state.setPage, pageSizeOptions: state.pageSizes, onPageSizeChange: state.setPageSize }}
      />
      <ShareActionDialogs
        tenantId={extendTarget?.tenantId || revokeTarget?.tenantId || tenantContext?.tenantId || ''}
        extendTarget={extendTarget}
        revokeTarget={revokeTarget}
        onClose={() => {
          setExtendTarget(null)
          setRevokeTarget(null)
        }}
        onSuccess={(msg) => onNotice ? onNotice(msg) : setLocalNotice(msg)}
      />
    </div>
  )
}
