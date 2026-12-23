import { tx, useLanguage } from '@/lib/i18n'
import { useState } from 'react'
import type { FormEvent } from 'react'
import { Button } from '@/components/ui/button'
import { CheckField } from '@/components/ui/check-field'
import { DesktopNotice, ErrorNotice, Notice } from '@/components/ui/notice'
import { Section } from '@/components/ui/section'
import { QueryState } from '@/components/data/query-state'
import { useNotificationPolicy, useUpdateNotificationPolicy } from './hooks'
import { visibleEventTypes } from './types'
import { eventTypeLabels } from './labels'
import { useTenant } from '@/features/tenancy/use-tenant'
import { isFeatureEnabled } from '@/features/feature-flags/feature-flags'
import type { NotificationPolicy, PolicyInput } from './types'
import { useLargeScreen } from '@/hooks/use-large-screen'

function PolicyForm({ policy }: { policy: NotificationPolicy }) {
  useLanguage()
  const large = useLargeScreen()
  const save = useUpdateNotificationPolicy()
  const { tenant } = useTenant()
  const [changes, setChanges] = useState<Pick<PolicyInput, 'enabled' | 'recoveryNotifications'>>({})
  const enabled = changes.enabled ?? policy.enabled
  const recovery = changes.recoveryNotifications ?? policy.recoveryNotifications
  function change(field: 'enabled' | 'recoveryNotifications', value: boolean) {
    setChanges(current => ({ ...current, [field]: value === policy[field] ? undefined : value }))
  }
  function submit(event: FormEvent) {
    event.preventDefault()
    if (!large) return
    save.mutate(changes, { onSuccess: () => setChanges({}) })
  }

  return <Section card title={tx("Bildirim politikası")} description={tx(isFeatureEnabled('sms') ? "{0} · E-posta, webhook ve SMS ile uyarı bildirimleri." : "{0} · E-posta ve webhook ile uyarı bildirimleri.", { "0": tenant.name })} actions={large ? <>
    <Button type="submit" form="notification-policy-form" disabled={save.isPending}>{save.isPending ? tx('Kaydediliyor…') : tx('Politikayı kaydet')}</Button>
    <Button type="button" variant="ghost" disabled={save.isPending} onClick={() => setChanges({})}>{tx('Vazgeç')}</Button>
  </> : undefined}>
    <form id="notification-policy-form" onSubmit={submit} noValidate className="space-y-6">
      {large ? <>
        <CheckField role="switch" className="font-medium" label={tx("Bildirimler etkin")} checked={enabled} disabled={save.isPending} onChange={(event) => change('enabled', event.target.checked)} />
        <CheckField label={tx("Düzelme bildirimleri gönder")} checked={recovery} disabled={save.isPending} onChange={(event) => change('recoveryNotifications', event.target.checked)} />
      </> : <dl className="space-y-1 text-sm">
        <div><dt className="inline text-muted-foreground">{tx("Bildirimler etkin")}: </dt><dd className="inline text-foreground">{enabled ? tx('Açık') : tx('Kapalı')}</dd></div>
        <div><dt className="inline text-muted-foreground">{tx("Düzelme bildirimleri gönder")}: </dt><dd className="inline text-foreground">{recovery ? tx('Açık') : tx('Kapalı')}</dd></div>
        <div><dt className="inline text-muted-foreground">{tx("Olaylar")}: </dt><dd className="inline text-foreground">{visibleEventTypes().filter(type => policy.eventTypes.includes(type)).map(type => eventTypeLabels[type] ?? type).join(', ')}</dd></div>
      </dl>}
      {!large && <DesktopNotice />}
      {save.isError && <ErrorNotice error={save.error} />}
      {save.isSuccess && <Notice tone="success">{tx("Politika kaydedildi.")}</Notice>}
      {!policy.updatedAt && <span className="text-sm text-muted-foreground">{tx('Henüz kaydedilmedi; varsayılan değerler gösteriliyor.')}</span>}
    </form>
  </Section>
}

export function PolicySection() {
  useLanguage()
  const policy = useNotificationPolicy()
  return <QueryState isPending={policy.isPending} error={policy.error}>{policy.data && <PolicyForm policy={policy.data} />}</QueryState>
}
