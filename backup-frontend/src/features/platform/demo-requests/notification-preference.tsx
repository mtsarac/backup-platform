import { QueryState } from '@/components/data/query-state'
import { CheckField } from '@/components/ui/check-field'
import { DesktopNotice, ErrorNotice } from '@/components/ui/notice'
import { Section } from '@/components/ui/section'
import { tx, useLanguage } from '@/lib/i18n'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { useDemoNotificationPreference, useSetDemoNotificationPreference } from './hooks'

export function DemoNotificationPreference() {
  useLanguage()
  const large = useLargeScreen()
  const query = useDemoNotificationPreference()
  const save = useSetDemoNotificationPreference()
  return <Section card title={tx('Demo talebi bildirimi')} description={tx('Bildirim varsayılan olarak kapalıdır; yalnızca siz açarsanız gönderilir.')}>
    <QueryState isPending={query.isPending} error={query.error}>
      {query.data && <div className="space-y-3">
        {large ? <CheckField label={tx('Yeni demo taleplerinde bana bildirim gönder')} checked={save.isPending ? Boolean(save.variables) : query.data.enabled} disabled={save.isPending} onChange={(event) => save.mutate(event.target.checked)} /> : <>
          <p className="text-sm text-foreground">{tx('Yeni demo taleplerinde bana bildirim gönder')}: {query.data.enabled ? tx('Açık') : tx('Kapalı')}</p>
          <DesktopNotice />
        </>}
        {save.error && <ErrorNotice error={save.error} />}
      </div>}
    </QueryState>
  </Section>
}
