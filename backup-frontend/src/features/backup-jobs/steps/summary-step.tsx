import { tx, useLanguage } from '@/lib/i18n'
import { Button } from '@/components/ui/button'
import { Notice } from '@/components/ui/notice'
import { Section } from '@/components/ui/section'
import { JobSummary } from '@/features/backup-jobs/job-summary'
import { summaryInput } from '@/features/backup-jobs/job-summary-rows'
import type { EditSection } from '@/features/backup-jobs/job-wizard-model'
import type { JobFormState } from '@/features/backup-jobs/use-job-form'

function CreatedJobsGroup({ name, selected, results }: { name: string; selected: string[]; results: Record<string, string> }) {
  useLanguage()
  const failedCount = Object.values(results).filter(value => value !== 'ok').length
  return <Section card title={tx("Oluşturulacak işler")} description={tx("{0} veritabanı için ayrı Backup Job oluşturulur. Hiçbiri 'Kaydet' düğmesine basılana kadar oluşturulmaz.", { "0": selected.length })}>
    <ul className="space-y-1 text-sm">{selected.map(database => <li key={database}>{name} – {database}{results[database] === 'ok' && <span className="text-success">{' '}{tx("· Oluşturuldu")}</span>}{results[database] && results[database] !== 'ok' && <span role="alert" className="text-error">{' '}{tx("· Oluşturulamadı:")}{' '}{results[database]}</span>}</li>)}</ul>
    {failedCount > 0 && <p className="mt-3 text-sm text-muted-foreground">{tx("Başarısız olanlar yeniden denenebilir; oluşturulanlar tekrar gönderilmez.")}</p>}
  </Section>
}

export function StorageBlockedNotice({ onFix }: { onFix?: () => void }) {
  useLanguage()
  return <Notice tone="warning" title={tx("Depolama hedefi kaydedilemiyor")} action={onFix && <Button type="button" variant="outline" size="sm" aria-label={tx("Adıma git: Depolama (hedef sorunu)")} onClick={onFix}>{tx("Adıma git")}</Button>}>{onFix ? tx("Hedef depolama bağlantısı doğrulanamadı veya kullanılamıyor. Depolama adımında hedefi düzeltin.") : tx("Hedef depolama bağlantısı doğrulanamadı veya kullanılamıyor. Depolama bölümünde hedefi düzeltin.")}</Notice>
}

export function ReviewStep({ form, onGo, onAddStorage }: { form: JobFormState; onGo: (step: EditSection) => void; onAddStorage?: () => void }) {
  const { values } = form
  return <>
    <JobSummary {...summaryInput(form)} onGo={onGo} onAddStorage={onAddStorage} />
    {values.selected.length > 1 && <CreatedJobsGroup name={values.name} selected={values.selected} results={form.results} />}
    {form.cannotSave && <StorageBlockedNotice onFix={() => onGo('storage')} />}
  </>
}
