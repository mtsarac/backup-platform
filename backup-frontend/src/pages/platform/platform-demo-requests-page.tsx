import { PageHeader } from '@/components/ui/page-header'
import { DemoRequestsTable } from '@/features/platform/demo-requests/demo-requests-table'
import { DemoNotificationPreference } from '@/features/platform/demo-requests/notification-preference'
import { tx, useLanguage } from '@/lib/i18n'

export function PlatformDemoRequestsPage() {
  useLanguage()
  return <div className="space-y-6">
    <PageHeader title={tx('Demo talepleri')} description={tx('Ürün sayfasından gelen demo talepleri, en yenisi üstte.')} />
    <DemoRequestsTable />
    <DemoNotificationPreference />
  </div>
}
