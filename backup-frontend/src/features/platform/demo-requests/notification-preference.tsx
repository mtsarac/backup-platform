import { QueryState } from '@/components/data/query-state'
import { CheckField } from '@/components/ui/check-field'
import { ErrorNotice } from '@/components/ui/notice'
import { Section } from '@/components/ui/section'
import { tx, useLanguage } from '@/lib/i18n'
import { useDemoNotificationPreference, useSetDemoNotificationPreference } from './hooks'

export function DemoNotificationPreference() {
  useLanguage()
  const query = useDemoNotificationPreference()
  const save = useSetDemoNotificationPreference()
  return <Section title={tx('Demo talebi bildirimi')} description={tx('Bildirim varsayılan olarak kapalıdır; yalnızca siz açarsanız gönderilir.')}>
    <QueryState isPending={query.isPending} error={query.error}>
      {query.data && <div className="space-y-3">
        <CheckField label={tx('Yeni demo taleplerinde bana bildirim gönder')} checked={save.isPending ? Boolean(save.variables) : query.data.enabled} disabled={save.isPending} onChange={(event) => save.mutate(event.target.checked)} />
        {save.error && <ErrorNotice error={save.error} />}
      </div>}
    </QueryState>
  </Section>
}
