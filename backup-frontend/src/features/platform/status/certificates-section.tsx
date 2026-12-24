import { tx, useLanguage } from '@/lib/i18n'
import { EmptyState } from '@/components/ui/empty-state'
import { Section, SettingRow, SettingRows } from '@/components/ui/section'
import { StatusBadge } from '@/components/ui/status-badge'
import { ErrorNotice } from '@/components/ui/notice'
import { useSystemStatus } from '../hooks'
import { certificateDetail, certificateExpiry, certificateLabel, certificateSourceLabels, certificateVariant } from './attention'

const sourceOrder = ['agent_mtls', 'issuer', 'public_https', 'agent_credential']

export function CertificatesSection() {
  useLanguage()
  const status = useSystemStatus()
  const entries = [...(status.data?.certificates ?? [])].sort((a, b) => sourceOrder.indexOf(a.source) - sourceOrder.indexOf(b.source))
  return <Section card title={tx('Sertifikalar')} description={tx('Bilgisayar, veren ve genel HTTPS sertifikalarının durumu.')}>
    {status.error && <ErrorNotice error={status.error} onRetry={() => void status.refetch()} />}
    {status.isPending && <div className="h-24 animate-pulse rounded-lg bg-muted" />}
    {status.isSuccess && (entries.length === 0
      ? <EmptyState title={tx('Sertifika kaydı yok')} message={tx('Henüz izlenen bir sertifika yok.')} />
      : <SettingRows>
        {entries.map(entry => <SettingRow key={entry.source}
          name={certificateSourceLabels[entry.source] ?? entry.subject}
          value={<span className="flex flex-wrap items-center gap-x-3 gap-y-1"><StatusBadge variant={certificateVariant(entry.state)}>{certificateLabel(entry.state)}</StatusBadge>{certificateDetail(entry) && <span>{certificateDetail(entry)}</span>}<span className="text-muted-foreground">{certificateExpiry(entry)}</span></span>} />)}
      </SettingRows>)}
  </Section>
}
