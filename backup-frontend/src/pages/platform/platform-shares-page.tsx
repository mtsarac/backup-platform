import { useState } from 'react'
import { AccessDenied } from '@/components/auth/access-denied'
import { Button } from '@/components/ui/button'
import { PageHeader } from '@/components/ui/page-header'
import { Section } from '@/components/ui/section'
import { platformCrumb } from '@/features/platform/crumbs'
import { TenantPicker } from '@/features/platform/tenant-picker'
import { useUrlParams } from '@/features/lists/url-params'
import { CreatePlatformShareDialog } from '@/features/shares/create-platform-share-dialog'
import { usePlatformShares } from '@/features/shares/hooks'
import { downloadAttemptsListConfig } from '@/features/shares/download-attempts-config'
import { DownloadAttemptsList } from '@/features/shares/download-attempts-list'
import { SharesTable } from '@/features/shares/shares-table'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { isForbidden } from '@/lib/api/client'
import { platformOnlyMessage } from '@/lib/api/failure-messages'
import { tx, useLanguage } from '@/lib/i18n'
export function PlatformSharesPage() {
  useLanguage()
  const large = useLargeScreen()
  const { get, update } = useUrlParams()
  const tenantId = get('tenantId')
  const [createOpen, setCreateOpen] = useState(false)
  const query = usePlatformShares({ tenantId })
  const shares = query.data ?? []
  return (
    <div className="space-y-6">
      <PageHeader
        crumbs={[platformCrumb, { label: tx('Paylaşılan yedekler') }]}
        title={tx('Paylaşılan yedekler')}
        actions={
          large && <Button onClick={() => setCreateOpen(true)}>
            {tx('Paylaşım oluştur')}
          </Button>
        }
      />


      {isForbidden(query.error) ? <AccessDenied what={platformOnlyMessage()} /> : (
        <SharesTable
          shares={shares}
          showTenant
          isPending={query.isPending}
          error={query.error}
          onRetry={() => void query.refetch()}
          tenantFilter={<TenantPicker value={tenantId} onChange={(value) => update({ tenantId: value, [downloadAttemptsListConfig.pageKey]: '' })} />}
          emptyMessage={
            tenantId
              ? tx('Seçilen filtrelere uygun paylaşım bulunamadı.')
              : tx('Henüz paylaşım yapılmamış.')
          }
        />
      )}

      <Section title={tx('İndirme girişimleri')} description={tx('Paylaşımlar ve yedek dosyaları üzerinden yapılan tüm indirme girişimleri.')}>
        <DownloadAttemptsList scope={{ route: 'platform', tenantId: tenantId || undefined }} />
      </Section>


      {createOpen && (
        <CreatePlatformShareDialog
          initialTenantId={tenantId}
          onClose={() => setCreateOpen(false)}
        />
      )}
    </div>
  )
}
