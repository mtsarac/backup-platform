import { Link, useParams, useSearchParams } from 'react-router-dom'
import { tx, useLanguage } from '@/lib/i18n'
import { QueryState } from '@/components/data/query-state'
import { PageHeader } from '@/components/ui/page-header'
import { buttonVariants } from '@/components/ui/button-variants'
import { EmptyState } from '@/components/ui/empty-state'
import { DesktopNotice } from '@/components/ui/notice'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { useQuery } from '@tanstack/react-query'
import { getBackupJob } from '@/features/backup-jobs/api'
import { useBackupJobs } from '@/features/backup-jobs/hooks'
import { ChainRestoreWizard } from '@/features/restores/chain-restore-wizard'
import { useTenant } from '@/features/tenancy/use-tenant'

export function ChainRestorePage() {
  useLanguage()
  const large = useLargeScreen()
  const { id = '' } = useParams()
  const [search] = useSearchParams()
  const { tenantId } = useTenant()
  const jobs = useBackupJobs()
  const job = jobs.data?.find((item) => item.id === id)
  const detail = useQuery({ queryKey: ['tenant', tenantId, 'backup-jobs', id, 'detail'], queryFn: ({ signal }) => getBackupJob(tenantId, id, signal), enabled: Boolean(job) })
  return <QueryState isPending={jobs.isPending} error={jobs.error}>
    {job ? <>
      <PageHeader crumbs={[{ label: tx('Yedekleme işleri'), to: `/tenants/${tenantId}/backup-jobs` }, { label: job.name }]}
        title={tx('Geri yükle')} description={job.configuration.database} />
      {large ? <ChainRestoreWizard tenantId={tenantId} job={job} initialAt={search.get('at') ?? undefined} earliestAt={detail.data?.restorableWindow?.earliestAt} windowLatestAt={detail.data?.restorableWindow?.latestAt} /> : <DesktopNotice />}
    </> : <EmptyState message={tx('Yedekleme işi bulunamadı.')} action={<Link className={buttonVariants()} to={`/tenants/${tenantId}/backup-jobs`}>{tx('Yedekleme işlerine git')}</Link>} />}
  </QueryState>
}
