import { tx, useLanguage } from '@/lib/i18n'
import { useEffect, useState } from 'react'
import { Link } from 'react-router-dom'
import { Button } from '@/components/ui/button'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { Section } from '@/components/ui/section'
import { ProgressBar } from '@/components/data/progress-bar'
import { StatusBadge } from '@/components/ui/status-badge'
import { restoreIneligibility } from '@/features/artifacts/restore-eligibility'
import { useBackup } from '@/features/backups/hooks'
import { isActiveRun } from '@/features/backups/presentation'
import type { BackupRun } from '@/features/backups/types'
import { RestoreTestStarter } from '@/features/restores/verification'
import { useRestore } from '@/features/restores/hooks'
import { useTenant } from '@/features/tenancy/use-tenant'
import { formatBytes, formatDateTime, formatPercent } from '@/lib/format'
import { failureMessage } from '@/lib/api/failure-messages'
import { restorePath } from '@/lib/routes'

type Phase = 'preparing' | 'backing-up' | 'verifying' | 'done'

const phaseLabel = (phase: Phase) => ({ preparing: tx('Hazırlanıyor'), 'backing-up': tx('Yedek alınıyor'), verifying: tx('Doğrulanıyor'), done: tx('Tamamlandı') })[phase]

function runPhase(run: Pick<BackupRun, 'status'> & { attempts: BackupRun['attempts'] }): Phase {
  if (run.status === 'Succeeded') return 'done'
  const stage = run.attempts.at(-1)?.progressStage
  if (stage === 'Verifying') return 'verifying'
  return stage === 'BackingUp' || stage === 'Backup' || stage === 'Uploading' || stage === 'Finalizing' ? 'backing-up' : 'preparing'
}

export function ProgressStep({ items, runIds, base }: { items: readonly { key: string; name: string }[]; runIds: Record<string, string>; base: string }) {
  useLanguage()
  const [finished, setFinished] = useState<ReadonlySet<string>>(new Set())
  const allDone = items.every(item => finished.has(item.key))
  return <Section title={tx('İlk yedek')}><div className="space-y-4">
    <ul className="divide-y divide-border">{items.map(item => <li key={item.key} className="py-4 first:pt-0 last:pb-0">
      <ItemProgress runId={runIds[item.key]!} name={item.name} onFinished={() => setFinished(previous => new Set(previous).add(item.key))} />
    </li>)}</ul>
    <Link className="inline-block text-primary hover:underline" to={base}>{allDone ? tx('Ana sayfaya git') : tx('Arka planda devam etsin')}</Link>
  </div></Section>
}

function ItemProgress({ runId, name, onFinished }: { runId: string; name: string; onFinished: () => void }) {
  useLanguage()
  const { tenantId } = useTenant()
  const query = useBackup(runId)
  const run = query.data
  const finishedNow = Boolean(run && !isActiveRun(run.status))
  useEffect(() => { if (finishedNow) onFinished() }, [finishedNow]) // eslint-disable-line react-hooks/exhaustive-deps
  if (query.error) return <ErrorNotice title={name} error={query.error} onRetry={() => void query.refetch()} />
  if (!run) return <p role="status" className="text-sm text-muted-foreground">{tx('{0}: Hazırlanıyor', { '0': name })}</p>
  if (run.status !== 'Succeeded' && !isActiveRun(run.status)) {
    const failureCode = run.reasonCode ?? run.retry.lastFailureCode ?? (run.status === 'AgentLost' ? 'AgentLost' : null)
    const failureScope = run.configuration.engine === 'file-system' ? 'fileBackup' : undefined
    return <Notice tone="warning" title={tx('{0}: ilk yedek alınamadı', { '0': name })}>
      {failureCode ? failureMessage(failureCode, failureScope) : tx('Ayrıntı için yedeğin sayfasına bakın.')} <Link className="text-primary hover:underline" to={`/tenants/${tenantId}/backup-runs/${run.id}`}>{tx('Ayrıntı')}</Link>
    </Notice>
  }
  const phase = runPhase(run)
  const percent = run.attempts.at(-1)?.progressPercent
  const artifact = run.attempts.flatMap(attempt => attempt.artifacts)[0]
  const shown = phase === 'done' ? 100 : percent
  return <div className="space-y-3">
    <div className="flex flex-wrap items-center justify-between gap-2">
      <h3 className="font-medium text-foreground">{name}</h3>
      {phase === 'done' ? <StatusBadge level="safe">{phaseLabel(phase)}</StatusBadge> : <StatusBadge level="running">{phaseLabel(phase)}</StatusBadge>}
    </div>
    <ProgressBar label={tx('{0}: ilerleme', { '0': name })} value={shown} valueText={shown == null ? phaseLabel(phase) : tx('{0} · {1}', { '0': phaseLabel(phase), '1': formatPercent(shown, { maximumFractionDigits: 0 }) })} />
    <p role="status" className="sr-only">{tx('{0}: {1}', { '0': name, '1': phaseLabel(phase) })}</p>
    {phase === 'done' && <div className="space-y-4">
      <p className="font-medium text-foreground">{tx('İlk yedeğiniz alındı ve doğrulandı')}</p>
      <dl className="grid gap-x-6 gap-y-1 text-sm sm:grid-cols-2">
        {artifact && <div><dt className="text-muted-foreground">{tx('Boyut')}</dt><dd>{formatBytes(artifact.sizeBytes)}</dd></div>}
        <div><dt className="text-muted-foreground">{tx('Zaman')}</dt><dd>{formatDateTime(run.completedAt)}</dd></div>
      </dl>
      {artifact && <TrialRestore tenantId={tenantId} artifact={artifact} />}
    </div>}
  </div>
}

function TrialRestore({ tenantId, artifact }: { tenantId: string; artifact: NonNullable<BackupRun['attempts'][number]['artifacts'][number]> }) {
  useLanguage()
  const [choice, setChoice] = useState<{ skipped: true } | { restoreId: string } | null>(null)
  const blocked = restoreIneligibility(artifact)
  return <div className="space-y-3">
    <div className="space-y-1">
      <h4 className="font-medium text-foreground">{tx('Deneme geri yüklemesi')}</h4>
      <p className="text-sm text-muted-foreground">{tx('Yedeği yeni bir veritabanı olarak geri yükler; asıl verinize dokunmaz.')}</p>
    </div>
    {choice && 'skipped' in choice ? <p className="text-sm text-muted-foreground">{tx('Atlandı.')}</p>
      : choice ? <RestoreOutcome tenantId={tenantId} restoreId={choice.restoreId} />
      : blocked ? <p className="text-sm text-muted-foreground">{blocked}</p>
      : <div className="flex flex-wrap items-end gap-3">
        <RestoreTestStarter tenantId={tenantId} artifact={artifact} label={tx('Geri yüklemeyi dene')} onStarted={restoreId => setChoice({ restoreId })} />
        <Button type="button" variant="outline" onClick={() => setChoice({ skipped: true })}>{tx('Atla')}</Button>
      </div>}
  </div>
}

function RestoreOutcome({ tenantId, restoreId }: { tenantId: string; restoreId: string }) {
  useLanguage()
  const restore = useRestore(restoreId)
  return <div role="status" className="flex flex-wrap items-center gap-3 text-sm">
    {restore.data ? <StatusBadge status={restore.data.verificationOutcome ?? restore.data.status} domain={restore.data.verificationOutcome ? 'verification' : 'general'} /> : <span>{tx('Başlatıldı')}</span>}
    <Link className="text-primary hover:underline" to={restorePath(tenantId, restoreId)}>{tx('Ayrıntı')}</Link>
  </div>
}
