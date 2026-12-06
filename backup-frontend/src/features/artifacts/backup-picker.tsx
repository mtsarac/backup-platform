import { tx, useLanguage } from '@/lib/i18n'
import { ErrorNotice } from '@/components/ui/notice'
import { SearchablePicker } from '@/components/ui/searchable-picker'
import { useArtifact, useArtifacts } from '@/features/artifacts/hooks'
import { backupOption } from '@/features/artifacts/backup-option'

const loaded = { page: 1, pageSize: 100 } as const

export function BackupPicker({ tenantId, value, onChange }: { tenantId: string; value: string; onChange: (id: string) => void }) {
  useLanguage()
  const list = useArtifacts(tenantId, loaded)
  const options = (list.data?.items ?? []).map(backupOption)
  const outside = useArtifact(tenantId, value && list.data && !options.some(option => option.value === value) ? value : '')
  return <div className="space-y-2">
    <SearchablePicker label={tx("Yedek dosyası")} placeholder={tx("Tüm yedek dosyaları")} options={options} value={value} onChange={onChange}
      selectedLabel={outside.data ? backupOption(outside.data).label : undefined} disabled={list.isPending} />
    {list.error && <ErrorNotice title={tx("Yedek dosyaları yüklenemedi")} error={list.error} />}
  </div>
}
