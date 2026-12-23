import { tx, useLanguage } from '@/lib/i18n'
import { Link } from 'react-router-dom'
import { buttonVariants } from '@/components/ui/button-variants'
import { Button } from '@/components/ui/button'
import { linkClass } from '@/components/ui/form-styles'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import type { Agent } from '@/features/agents/types'
import { useDiscoveryAgents, useDiscoveryInstances, useAutoRescan } from '@/features/discovery/hooks'
import { canCreateJob, isRescanThrottled, supportsDiscovery } from '@/features/discovery/status'
import { useTenant } from '@/features/tenancy/use-tenant'
import { discoveryInstancePath } from '@/lib/routes'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { DesktopRequiredError } from '@/lib/desktop-only'

export function AddedComputerGuide({ agent, agentId, onDismiss }: { agent: Agent | undefined; agentId: string; onDismiss: () => void }) {
  useLanguage()
  const large = useLargeScreen()
  const { tenantId } = useTenant()
  const capable = supportsDiscovery(agent?.capabilities)
  const { data: statuses, scanning: polling } = useDiscoveryAgents(capable, agentId)
  const { rescan, deciding } = useAutoRescan(agentId, capable, statuses?.items)
  const instances = useDiscoveryInstances({ agentId }, capable)
  const dismiss = <Button variant="outline" onClick={onDismiss}>{tx('Kapat')}</Button>
  if (rescan.error && !isRescanThrottled(rescan.error) && !(rescan.error instanceof DesktopRequiredError)) return <ErrorNotice error={rescan.error} onRetry={large ? () => rescan.mutate(agentId) : undefined} />

  const scanning = !capable || deciding || polling || !instances.data
  const found = instances.data?.items.filter(item => item.presence === 'Present') ?? []
  const usable = found.find(item => canCreateJob(item) && item.databaseCounts.backupEligible > 0)
  const needsLogin = found.filter(item => item.access === 'CredentialsRequired')
  const jobsNew = `/tenants/${tenantId}/backup-jobs/new`
  const next = <Link className={buttonVariants()} to={`/tenants/${tenantId}/first-backup`}>{tx('İlk yedeği almaya devam et')}</Link>
  const actions = <span className="flex flex-wrap justify-end gap-2">{dismiss}{next}</span>
  if (agent?.connectivity === 'offline') return <Notice tone="info" action={actions}>{tx('Bu bilgisayar şu anda çevrimdışı; tarama bilgisayar yeniden bağlandığında çalışır.')}</Notice>
  if (scanning) return <Notice tone="info" action={actions}>{tx('Bilgisayar eklendi. Veritabanları taranıyor, birkaç saniye sürer.')}</Notice>
  if (usable) return <Notice tone="success" action={<span className="flex flex-wrap justify-end gap-2">{dismiss}<Link className={buttonVariants({ variant: 'outline' })} to={`${jobsNew}?${new URLSearchParams({ discoveryInstance: usable.id })}`}>{tx('Yedekleme işi oluştur')}</Link>{next}</span>}>{tx('Yedeklemek istediğiniz veritabanını seçin.')}</Notice>
  if (needsLogin.length > 0) return <Notice tone="warning" action={actions}>{tx('Bilgisayarda veritabanı sunucusu bulundu. Yedek alabilmek için sunucuyu açıp giriş bilgilerini girin:')} {needsLogin.map((item, index) => <span key={item.id}>{index > 0 && ', '}<Link className={linkClass} to={discoveryInstancePath(tenantId, item.id)}>{item.displayName}</Link></span>)}</Notice>
  return <Notice tone="info" action={actions}>{tx('Bu bilgisayarda veritabanı bulunamadı; dosya yedeklemek veya elle eklemek için')} <Link className={linkClass} to={jobsNew}>{tx('Elle yapılandır')}</Link></Notice>
}
