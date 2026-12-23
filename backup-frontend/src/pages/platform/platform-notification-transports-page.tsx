import { tx, useLanguage } from '@/lib/i18n'
import { Card } from '@/components/ui/card'
import { DesktopNotice } from '@/components/ui/notice'
import { Fact, Facts } from '@/components/ui/section'
import { QueryState } from '@/components/data/query-state'
import { useNotificationTransports } from '@/features/platform/notifications/hooks'
import { EmailTransportCard, SmsTransportCard } from '@/features/platform/notifications/transport-forms'
import { isFeatureEnabled } from '@/features/feature-flags/feature-flags'
import { platformOnlyMessage } from '@/lib/api/failure-messages'
import { NotificationAdministration } from '@/features/platform/notifications/administration'

import { useDesktopPage } from '@/hooks/use-large-screen'
export function PlatformNotificationTransportsPage() {
  useLanguage()
  const query = useNotificationTransports()
  const { large, available } = useDesktopPage()
  return <div className="space-y-6">
    <QueryState forbiddenMessage={platformOnlyMessage} isPending={query.isPending} error={query.error}>
      {query.data && !large && <Card padding="lg">
        <Facts columns={1}>
          <Fact label={tx('E-posta')}>{query.data.email.enabled && query.data.email.configured ? tx('Çalışıyor') : query.data.email.configured ? tx('Kapalı') : tx('Kurulmadı')}</Fact>
          <Fact label={tx('Gönderen adresi')}>{query.data.email.fromAddress ?? '-'}</Fact>
          <Fact label={tx('SMTP parolası')}>{query.data.email.hasSecret ? tx('Kayıtlı') : tx('Ayarlanmadı')}</Fact>
          {isFeatureEnabled('sms') && query.data.sms && <>
            <Fact label={tx('SMS')}>{query.data.sms.enabled && query.data.sms.configured ? tx('Çalışıyor') : query.data.sms.configured ? tx('Kapalı') : tx('Kurulmadı')}</Fact>
            <Fact label={tx('Gönderen')}>{query.data.sms.sender ?? '-'}</Fact>
            <Fact label={tx('SMS kimlik bilgisi')}>{query.data.sms.hasSecret ? tx('Kayıtlı') : tx('Ayarlanmadı')}</Fact>
          </>}
        </Facts>
      </Card>}
      {query.data && available && <div hidden={!large}>
        <Card padding="lg"><EmailTransportCard transport={query.data.email} /></Card>
        {isFeatureEnabled('sms') && query.data.sms && <Card padding="lg"><SmsTransportCard transport={query.data.sms} /></Card>}
      </div>}
    </QueryState>
    {!large && <DesktopNotice />}
    <NotificationAdministration />
  </div>
}
