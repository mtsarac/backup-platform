import { useState } from 'react'
import { AccessDenied } from '@/components/auth/access-denied'
import { Button } from '@/components/ui/button'
import { PageHeader } from '@/components/ui/page-header'
import { Tabs } from '@/components/ui/tabs'
import { TenantPicker } from '@/features/platform/tenant-picker'
import { useUrlParams } from '@/features/lists/url-params'
import { useListState } from '@/features/lists/use-list-state'
import { CreatePlatformShareDialog } from '@/features/shares/create-platform-share-dialog'
import { usePlatformShares } from '@/features/shares/hooks'
import { downloadAttemptsListConfig } from '@/features/shares/download-attempts-config'
import { DownloadAttemptsList } from '@/features/shares/download-attempts-list'
import { SharesTable } from '@/features/shares/shares-table'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { isForbidden } from '@/lib/api/client'
import { platformOnlyMessage } from '@/lib/api/failure-messages'
import { tx, useLanguage } from '@/lib/i18n'
const tabs = [
  { value: 'shares', get label() { return tx('Paylaşımlar') } },
  { value: 'attempts', get label() { return tx('İndirme girişimleri') } },
] as const

export function PlatformSharesPage() {
  useLanguage()
  const large = useLargeScreen()
  const { get, update } = useUrlParams()
  const tenantId = get('tenantId')
  const [createOpen, setCreateOpen] = useState(false)
  const query = usePlatformShares({ tenantId })
  const shares = query.data ?? []
  const attempts = useListState(downloadAttemptsListConfig)
  const { result, shareId, artifactId, userId } = attempts.filters
  const linkedToAttempts = Boolean(attempts.search || result || shareId || artifactId || userId || !attempts.defaultSort || attempts.page > 1)
  const tab = tabs.find((item) => item.value === get('tab'))?.value ?? (linkedToAttempts ? 'attempts' : 'shares')
  const tenantFilter = <TenantPicker value={tenantId} onChange={(value) => update({ tenantId: value, [downloadAttemptsListConfig.pageKey]: '' })} />
  return (
    <div className="space-y-6">
      <PageHeader
        title={tx('Paylaşılan yedekler')}
        actions={
          large && <Button onClick={() => setCreateOpen(true)}>
            {tx('Paylaşım oluştur')}
          </Button>
        }
      />


      <div>
        <Tabs label={tx('Paylaşım bölümleri')} idPrefix="shares" value={tab} items={tabs} onChange={(value) => update({ tab: value })} />
        <div role="tabpanel" id={`shares-panel-${tab}`} aria-labelledby={`shares-tab-${tab}`} className="space-y-4">
          {tab === 'shares' && (isForbidden(query.error) ? <AccessDenied what={platformOnlyMessage()} /> : (
            <SharesTable
              shares={shares}
              showTenant
              isPending={query.isPending}
              error={query.error}
              onRetry={() => void query.refetch()}
              tenantFilter={tenantFilter}
              emptyMessage={
                tenantId
                  ? tx('Seçilen filtrelere uygun paylaşım bulunamadı.')
                  : tx('Henüz paylaşım yapılmamış.')
              }
            />
          ))}
          {tab === 'attempts' && <>
            <p className="text-sm text-muted-foreground">{tx('Paylaşımlar ve yedek dosyaları üzerinden yapılan tüm indirme girişimleri.')}</p>
            <DownloadAttemptsList scope={{ route: 'platform', tenantId: tenantId || undefined }} tenantFilter={tenantFilter} />
          </>}
        </div>
      </div>

      {createOpen && (
        <CreatePlatformShareDialog
          initialTenantId={tenantId}
          onClose={() => setCreateOpen(false)}
        />
      )}
    </div>
  )
}
