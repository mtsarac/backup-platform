import { tx, useLanguage } from '@/lib/i18n'
import { Button } from '@/components/ui/button'
import { SettingRow, SettingRows } from '@/components/ui/section'
import { Question } from '@/features/backup-jobs/job-form-fields'
import { summaryRows, type SummaryInput } from '@/features/backup-jobs/job-summary-rows'
import type { EditSection } from '@/features/backup-jobs/job-wizard-model'

export function JobSummary(props: SummaryInput & { onGo: (step: EditSection) => void; onAddStorage?: () => void }) {
  useLanguage()
  return <Question title={tx("Her şey doğru mu?")} why={tx("Kaydet'e basmadan önce neyin oluşturulacağını son kez görürsünüz; hiçbir şey o ana kadar değişmez.")}>
    <SettingRows>
      {summaryRows(props).map(({ label, step, value }) => <SettingRow key={label} name={label}
        value={<>{value}{step === 'storage' && props.onAddStorage && <Button type="button" variant="outline" size="sm" className="mt-2 block" onClick={props.onAddStorage}>{tx("Yeni depolama ekle")}</Button>}</>}
        action={<Button type="button" variant="outline" size="sm" aria-label={tx("Değiştir: {0}", { "0": label })} onClick={() => props.onGo(step)}>{tx("Değiştir")}</Button>} />)}
    </SettingRows>
  </Question>
}
