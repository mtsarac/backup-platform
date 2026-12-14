import { tx, useLanguage } from '@/lib/i18n'
import { X } from 'lucide-react'
import { Link } from 'react-router-dom'
import { RelativeTime } from '@/components/data/relative-time'
import { Badge } from '@/components/ui/badge'
import { Button } from '@/components/ui/button'
import { buttonVariants } from '@/components/ui/button-variants'
import { ErrorNotice } from '@/components/ui/notice'
import { Fact, Facts, Section } from '@/components/ui/section'
import { Sheet, SheetClose, SheetDescription, SheetPopup, SheetTitle } from '@/components/ui/sheet'
import { StatusBadge } from '@/components/ui/status-badge'
import { artifactState } from '@/features/artifacts/format'
import { restoreIneligibility } from '@/features/artifacts/restore-eligibility'
import type { HistoryEntry } from '@/features/backups/history'
import { SizeAnomalyComparison } from '@/features/backups/size-anomaly'
import { restoreModeLabel, targetStateLabel } from '@/features/restores/presentation'
import { sourceBackupLabel, useSourceDatabaseName } from '@/features/restores/source-backup'
import { useTenant } from '@/features/tenancy/use-tenant'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { formatBytes, formatDuration } from '@/lib/format'
import { statusLabel } from '@/lib/status'
import { ArtifactDetail } from '@/pages/artifacts/artifact-detail-page'

function kindLabel(entry: HistoryEntry): string {
  return entry.kind === 'backup' ? tx('Yedekleme') : tx('Geri yükleme')
}

function BackupSheetBody({ entry }: { entry: HistoryEntry }) {
  useLanguage()
  const { tenantId } = useTenant()
  const large = useLargeScreen()
  const run = entry.run!
  const artifact = entry.artifact
  const failureCode = run.reasonCode ?? run.retry.lastFailureCode ?? (run.status === 'AgentLost' ? 'AgentLost' : null)
  const canRestore = Boolean(run.status === 'Succeeded' && artifact && artifactState(artifact) !== 'DeleteFailed' && !restoreIneligibility(artifact))
  return <>
    {(run.status === 'Failed' || run.status === 'AgentLost') && failureCode && <ErrorNotice failureCode={failureCode} />}
    <SizeAnomalyComparison run={run} />
    <Section title={tx('Yedekleme denemesi özeti')}>
      <Facts columns={2}>
        <Fact label={tx('Yedekleme bilgisayarı')}>{entry.computer}</Fact>
        <Fact label={tx('Veritabanı')}>{run.configuration.database}</Fact>
        <Fact label={tx('Başlangıç')}><RelativeTime value={run.startedAt} /></Fact>
        <Fact label={tx('Süre')}>{formatDuration(run.startedAt, run.completedAt)}</Fact>
        {artifact && <Fact label={tx('Yedek dosyası')}>{formatBytes(artifact.sizeBytes)}</Fact>}
      </Facts>
    </Section>
    {artifact && <ArtifactDetail id={artifact.id} />}
    <div className="flex flex-wrap items-center gap-2">
      {large && canRestore && <Link className={buttonVariants()} to={`/tenants/${tenantId}/backup-runs/${run.id}/restore`}>{tx('Geri yükle')}</Link>}
      <Link className={buttonVariants({ variant: 'outline' })} to={`/tenants/${tenantId}/backup-runs/${run.id}`}>{tx('Ayrıntıyı aç')}</Link>
    </div>
  </>
}

function RestoreSheetBody({ entry }: { entry: HistoryEntry }) {
  useLanguage()
  const { tenantId } = useTenant()
  const restore = entry.restore!
  const source = useSourceDatabaseName(restore)
  return <>
    {restore.failureCode && <ErrorNotice failureCode={restore.failureCode} />}
    <Section title={tx('Geri yükleme özeti')}>
      <Facts columns={2}>
        <Fact label={tx('Hedef veritabanı')}>{restore.databaseName}</Fact>
        <Fact label={tx('Yedekleme bilgisayarı')}>{entry.computer}</Fact>
        <Fact label={tx('Yöntem')}>{restore.options.files ? tx('Dosya / klasör geri yükleme') : restoreModeLabel(restore.mode)}</Fact>
        <Fact label={tx('Kaynak yedek')}>{sourceBackupLabel(source.name, source.createdAt)}</Fact>
        <Fact label={tx('Başlangıç')}><RelativeTime value={restore.startedAt} /></Fact>
        <Fact label={tx('Süre')}>{formatDuration(restore.startedAt, restore.completedAt)}</Fact>
        <Fact label={tx('Hedef durumu')}>{targetStateLabel(restore.targetState, Boolean(restore.options.files))}</Fact>
        {restore.purpose === 'Verification' && <Fact label={tx('Doğrulama sonucu')}>{statusLabel('general', restore.verificationOutcome ?? restore.status)}</Fact>}
      </Facts>
    </Section>
    <div className="flex flex-wrap items-center gap-2">
      <Link className={buttonVariants({ variant: 'outline' })} to={`/tenants/${tenantId}/restores/${restore.id}`}>{tx('Ayrıntıyı aç')}</Link>
    </div>
  </>
}

export function HistoryDetailSheet({ entry, onClose }: { entry: HistoryEntry | null; onClose: () => void }) {
  useLanguage()
  return <Sheet open={entry !== null} onOpenChange={(open) => { if (!open) onClose() }}>
    {entry && <SheetPopup aria-labelledby="history-detail-title" className="w-[40rem] max-w-[100vw]">
      <div className="flex items-start gap-3 px-6 pb-2 pt-6">
        <div className="min-w-0 flex-1 space-y-2">
          <div className="flex flex-wrap items-center gap-2">
            <StatusBadge status={entry.status} className="shrink-0 whitespace-nowrap" />
            <Badge className="shrink-0 whitespace-nowrap">{kindLabel(entry)}</Badge>
          </div>
          <SheetTitle id="history-detail-title" className="text-lg font-semibold text-foreground">{entry.title}</SheetTitle>
          <SheetDescription className="text-sm text-muted-foreground">{`${entry.computer} · ${formatDuration(entry.startedAt, entry.completedAt)}`}</SheetDescription>
        </div>
        <SheetClose render={<Button type="button" variant="ghost" size="icon" aria-label={tx('Kapat')}><X aria-hidden="true" className="size-4" /></Button>} />
      </div>
      <div className="min-h-0 flex-1 space-y-6 overflow-y-auto px-6 py-2 [&_dl]:lg:grid-cols-2! [&_[data-variant]]:shrink-0 [&_[data-variant]]:whitespace-nowrap [&_button]:shrink-0">
        {entry.kind === 'backup' ? <BackupSheetBody entry={entry} /> : <RestoreSheetBody entry={entry} />}
      </div>
    </SheetPopup>}
  </Sheet>
}
