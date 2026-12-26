import { tx } from '@/lib/i18n'
import type { ReactNode } from 'react'
import { keepForLabel, schedulePresetLabel, type EditSection } from '@/features/backup-jobs/job-wizard-model'
import type { JobValues } from '@/features/backup-jobs/job-form-values'
import { encryptionStateLabel } from '@/features/artifact-encryption/labels'
import { destinationName } from '@/features/storage-connections/job-connection-picker-utils'
import type { ConnectionView } from '@/features/storage-connections/types'
import type { JobFormState } from '@/features/backup-jobs/use-job-form'
import { statusLabel } from '@/lib/status'

export interface SummaryInput { values: JobValues; agentLabel: string; connections: readonly ConnectionView[] }
function hostPort(host: string, port: number | null): string {
  if (!host) return '-'
  if (port === null || !Number.isInteger(port) || port < 1 || port > 65535) return host
  const colon = host.indexOf(':')
  if (colon >= 0 && colon === host.lastIndexOf(':') && /^\d+$/.test(host.slice(colon + 1))) return host
  if (colon >= 0) return `[${host}]:${port}`
  return `${host}:${port}`
}

export function summaryInput(form: JobFormState): SummaryInput {
  const { values, agent } = form
  const agentLabel = agent ? `${agent.hostName ?? tx('Adsız bilgisayar')} · ${statusLabel('agent', agent.operationalStatus)}` : values.agentId ? tx('Bilgisayar bulunamadı') : tx('Seçilmedi')
  return { values, agentLabel, connections: form.picker.connections }
}

export function summaryRows({ values, agentLabel, connections }: SummaryInput): { label: string; step: EditSection; value: ReactNode; missing?: boolean }[] {
  const { name, enabled, configuration: c, plan, retention } = values
  const retentionText = retention.enabled ? keepForLabel(retention.keepForSeconds) : tx('Hiç silinmesin')
  return [
    { label: tx('İş adı'), step: 'source', missing: !name, value: enabled ? name || '-' : tx("{0} (devre dışı)", { "0": name || '-' }) },
    { label: tx('Bilgisayar'), step: 'source', missing: !values.agentId, value: agentLabel },
    { label: tx('Kaynak'), step: 'source', missing: !c.database, value: c.engine === 'file-system'
      ? <>{tx('Dosya / Klasör')} · {c.database}<span className="block whitespace-pre-line">{(c.files?.paths ?? []).map(path => path === '.' ? tx('Klasörün tamamı') : path).join('\n')}</span></>
      : `${c.engine === 'mssql' ? 'Microsoft SQL Server' : 'PostgreSQL'} · ${c.database || '-'} (${hostPort(c.host, c.port)})` },
    { label: tx('Depolama'), step: 'storage', value: <>
      <ul className="space-y-1">{c.destinations.map((destination, index) => <li key={index}>{destinationName(destination, connections)}</li>)}</ul>
      {c.destinations.length > 1 && <span className="block text-sm text-muted-foreground">{tx("{0} hedeften en az {1} tanesi doğrulanmalıdır.", { "0": c.destinations.length, "1": c.requiredVerifiedReplicaCount })}</span>}
    </> },
    { label: tx('Zamanlama'), step: 'schedule', value: plan.filter(entry => entry.schedule.enabled).map(entry => `${statusLabel('backupType', entry.backupType)}: ${schedulePresetLabel(entry.schedule.cronExpression) ?? tx('Özel zamanlama')}`).join(' · ') || tx('Elle çalıştırılır (zamanlama yok)') },
    { label: tx('Saklama'), step: 'protection', value: retentionText },
    { label: tx('Şifreleme'), step: 'protection', value: encryptionStateLabel(c.encryptionPolicy) },
  ]
}
