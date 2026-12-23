import { useLanguage } from '@/lib/i18n'
import { Card } from '@/components/ui/card'
import { DesktopNotice } from '@/components/ui/notice'
import { QueryState } from '@/components/data/query-state'
import { useNotificationTransports } from '@/features/platform/notifications/hooks'
import { EmailTransportCard, SmsTransportCard } from '@/features/platform/notifications/transport-forms'
import { isFeatureEnabled } from '@/features/feature-flags/feature-flags'
import { platformOnlyMessage } from '@/lib/api/failure-messages'
import { NotificationAdministration } from '@/features/platform/notifications/administration'

import { useLargeScreen } from '@/hooks/use-large-screen'
export function PlatformNotificationTransportsPage() {
  useLanguage()
  const query = useNotificationTransports()
  const large = useLargeScreen()
  return <div className="space-y-6">
    {!large && <DesktopNotice />}
    <QueryState forbiddenMessage={platformOnlyMessage} isPending={query.isPending} error={query.error}>
      {query.data && large ? <>
        <Card padding="lg"><EmailTransportCard transport={query.data.email} /></Card>
        {isFeatureEnabled('sms') && query.data.sms && <Card padding="lg"><SmsTransportCard transport={query.data.sms} /></Card>}
      </> : null}
    </QueryState>
    {large && <NotificationAdministration />}
  </div>
}
