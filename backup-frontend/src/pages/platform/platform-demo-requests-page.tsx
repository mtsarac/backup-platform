import { QueryState } from '@/components/data/query-state'
import { PageHeader } from '@/components/ui/page-header'
import { platformCrumb } from '@/features/platform/crumbs'
import { DemoRequestsTable } from '@/features/platform/demo-requests/demo-requests-table'
import { useDemoRequests } from '@/features/platform/demo-requests/hooks'
import { DemoNotificationPreference } from '@/features/platform/demo-requests/notification-preference'
import { platformOnlyMessage } from '@/lib/api/failure-messages'
import { tx, useLanguage } from '@/lib/i18n'

export function PlatformDemoRequestsPage() {
  useLanguage()
  const query = useDemoRequests()
  return <div className="space-y-6">
    <PageHeader crumbs={[platformCrumb]} title={tx('Demo talepleri')} description={tx('Ürün sayfasından gelen demo talepleri, en yenisi üstte.')} />
    <QueryState forbiddenMessage={platformOnlyMessage} isPending={query.isPending} error={query.error}>
      <DemoRequestsTable rows={query.data ?? []} />
    </QueryState>
    <DemoNotificationPreference />
  </div>
}
