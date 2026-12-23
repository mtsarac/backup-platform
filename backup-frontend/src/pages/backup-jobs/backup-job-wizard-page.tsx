import { tx, useLanguage } from '@/lib/i18n'
import { Link, useLocation, useSearchParams } from 'react-router-dom'
import { DesktopNotice, ErrorNotice } from '@/components/ui/notice'
import { linkClass } from '@/components/ui/form-styles'
import { ArrowLeft } from 'lucide-react'
import { PageHeader } from '@/components/ui/page-header'
import { QueryState } from '@/components/data/query-state'
import { useTenant } from '@/features/tenancy/use-tenant'
import { useDiscoveryInstance } from '@/features/discovery/hooks'
import { selectableNames } from '@/features/discovery/job-prefill'
import { PlanGate } from '@/features/subscription/plan-access-notice'
import type { JobDraft } from '@/features/backup-jobs/job-form-values'
import { JobWizard } from '@/features/backup-jobs/job-wizard'
import { useDesktopPage } from '@/hooks/use-large-screen'

export function BackupJobWizardPage() {
  useLanguage()
  const { large, available } = useDesktopPage()
  const { tenantId } = useTenant()
  const [params] = useSearchParams()
  const routeState = useLocation().state as { returnState?: { draft?: JobDraft }; storageConnectionId?: string } | null
  const discoveryInstance = params.get('discoveryInstance') ?? ''
  const discovered = useDiscoveryInstance(discoveryInstance)
  const prefill = discovered.data ? { instance: discovered.data, databases: selectableNames(discovered.data, params.getAll('database')) } : undefined
  let body
  if (discoveryInstance && discovered.isPending) body = <QueryState isPending error={null} />
  else body = <>
    {discovered.error && <ErrorNotice title={tx("Keşfedilen veritabanları yüklenemedi")} error={discovered.error} onRetry={() => void discovered.refetch()} />}
    <JobWizard key={`${tenantId}:new`} prefill={prefill} draft={routeState?.returnState?.draft} storageConnectionId={routeState?.storageConnectionId} />
  </>
  return <div className="space-y-6">
    <PageHeader crumbs={[{ label: tx('Yedekleme işleri'), to: `/tenants/${tenantId}/backup-jobs` }, { label: tx('Yeni iş') }]} title={tx('Yeni yedekleme işi')} description={tx("Kaynak, depolama, zamanlama ve koruma ayarlarını adım adım belirleyin.")} />
    {!large && <>
      <DesktopNotice />
      <Link to={`/tenants/${tenantId}/backup-jobs`} className={`inline-flex items-center gap-1 text-sm ${linkClass}`}><ArrowLeft aria-hidden="true" className="size-4" />{tx('Yedekleme işleri')}</Link>
    </>}
    {available && <div hidden={!large}><PlanGate>{body}</PlanGate></div>}
  </div>
}
