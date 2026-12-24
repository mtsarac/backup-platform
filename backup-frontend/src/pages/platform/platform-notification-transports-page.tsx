import { tx, useLanguage } from '@/lib/i18n'
import { Button } from '@/components/ui/button'
import { DesktopNotice } from '@/components/ui/notice'
import { Section, SettingRow, SettingRows } from '@/components/ui/section'
import { StatusBadge } from '@/components/ui/status-badge'
import { QueryState } from '@/components/data/query-state'
import { useNotificationHistoryRetention, useNotificationTransports } from '@/features/platform/notifications/hooks'
import { EmailTransportCard, SmsTransportCard, WebhookTransportCard } from '@/features/platform/notifications/transport-forms'
import { redactedEndpoint } from '@/features/platform/notifications/redacted-endpoint'
import { transportVerdict } from '@/features/platform/notifications/transport-verdict'
import { isFeatureEnabled } from '@/features/feature-flags/feature-flags'
import { platformOnlyMessage } from '@/lib/api/failure-messages'
import { RetentionForm } from '@/features/platform/notifications/administration'
import { DiscardDialog, UnsavedChangesGuard } from '@/features/backup-jobs/discard-changes-link'
import { actionName } from '@/lib/accessible-name'

import { useDesktopPage } from '@/hooks/use-large-screen'
import { useOpenRow } from '@/hooks/use-open-row'

type Open = 'email' | 'sms' | 'webhook' | 'retention'

export function PlatformNotificationTransportsPage() {
  useLanguage()
  const query = useNotificationTransports()
  const retention = useNotificationHistoryRetention()
  const { large } = useDesktopPage()
  const row = useOpenRow<Open>()
  const failure = query.error ?? retention.error
  const email = query.data?.email
  const sms = isFeatureEnabled('sms') ? query.data?.sms : undefined
  const webhook = query.data?.webhook
  const change = (name: Open, title: string, label = tx('Değiştir')) => large && <Button ref={row.opener(name)} variant="outline" size="sm" aria-label={actionName(label, title)} onClick={() => row.show(name)}>{label}</Button>
  const transport = (name: 'email' | 'sms' | 'webhook', title: string, value: { configured: boolean; enabled: boolean }, sender: string | null, secretLabel: string, hasSecret: boolean) => {
    const status = transportVerdict(value)
    return <SettingRow name={title} value={<span className="flex flex-wrap items-center gap-2"><StatusBadge level={status.level}>{status.label}</StatusBadge>{sender && <span>{sender}</span>}{!large && <span className="text-muted-foreground">{secretLabel}: {hasSecret ? tx('Kayıtlı') : tx('Ayarlanmadı')}</span>}</span>} action={change(name, title, status.level === 'neutral' ? tx('Kur') : tx('Değiştir'))} />
  }

  return <div className="space-y-6">
    {row.open && <div hidden={!large}>
      {row.open === 'email' && email && <EmailTransportCard transport={email} onCancel={row.cancel} onDirtyChange={row.setDirty} />}
      {row.open === 'webhook' && webhook && <WebhookTransportCard transport={webhook} onCancel={row.cancel} onDirtyChange={row.setDirty} />}
      {row.open === 'sms' && sms && <SmsTransportCard transport={sms} onCancel={row.cancel} onDirtyChange={row.setDirty} />}
      {row.open === 'retention' && retention.data && <RetentionForm days={retention.data.retentionDays} onCancel={row.cancel} onDirtyChange={row.setDirty} />}
      <UnsavedChangesGuard dirty={row.dirty} />
      <DiscardDialog open={row.discarding} title={tx('Değişiklikler kaydedilmedi')} onClose={row.keep} onDiscard={row.close} />
    </div>}
    {(!row.open || !large) && <>
      <QueryState forbiddenMessage={platformOnlyMessage} isPending={query.isPending || retention.isPending} error={null}>
        {failure && <QueryState forbiddenMessage={platformOnlyMessage} isPending={false} error={failure} />}
        {(email || retention.data) && <Section card title={tx('Bildirim gönderimi')}>
          <SettingRows>
            {email && transport('email', tx('E-posta (SMTP)'), email, email.fromAddress, tx('SMTP parolası'), email.hasSecret)}
            {sms && transport('sms', tx('SMS ağ geçidi'), sms, sms.sender, tx('SMS kimlik bilgisi'), sms.hasSecret)}
            {webhook && transport('webhook', tx('Webhook'), webhook, redactedEndpoint(webhook.endpoint), tx('Webhook gizli değeri'), webhook.hasSecret)}
            {retention.data && <SettingRow name={tx('Bildirim geçmişi saklama süresi')} value={tx('{0} gün', { '0': retention.data.retentionDays })} action={change('retention', tx('Bildirim geçmişi saklama süresi'))} />}
          </SettingRows>
        </Section>}
      </QueryState>
      {!large && <DesktopNotice />}
    </>}
  </div>
}
