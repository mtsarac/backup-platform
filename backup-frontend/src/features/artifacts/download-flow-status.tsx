import { tx, useLanguage } from '@/lib/i18n'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import type { ErrorScope } from '@/lib/api/failure-messages'
import { formatBytes } from '@/lib/format'
import { DirectDownloadButton } from './direct-download-button'
import type { DownloadFlow } from './use-download-flow'

export function DownloadFlowStatus({ flow, unsafeAction = tx('Yeni bir indirme başlatın.'), hideError = false, scope, onRetry }: { flow: DownloadFlow; unsafeAction?: string; hideError?: boolean; scope?: ErrorScope; onRetry?: () => void }) {
  useLanguage()
  const { session, direct, status, state, unsafe, error } = flow
  const skipped = session?.skippedEntries ?? 0
  const failed = state === 'Failed' || (state === 'Ready' && Boolean(status?.failureCode))
  return <>
    {unsafe && <ErrorNotice what={tx("İndirme bağlantısı güvenli değil.")} action={unsafeAction} onRetry={onRetry} />}
    {error && !hideError ? <ErrorNotice error={error} scope={scope} onRetry={onRetry} /> : null}
    {skipped > 0 && <Notice tone="warning">{tx('Adı veya klasör derinliği sınırı aşan ya da bağlantı olan {0} öğe bu indirmeye dahil edilmedi.', { '0': skipped })}</Notice>}
    {direct && session && !failed && <DirectDownloadButton key={session.sessionId} session={session} onFinished={flow.forget} />}
    {session && !unsafe && !status && !error && <p role="status" className="text-sm text-muted-foreground">{tx("İndirme hazırlanıyor…")}</p>}
    {status && failed && <ErrorNotice title={tx("İndirme başarısız")} failureCode={status.failureCode} scope={scope} onRetry={onRetry} />}
    {status && !failed && <Notice tone={state === 'Completed' ? 'success' : 'info'}>
      {state === 'Preparing' ? tx('İndirme hazırlanıyor…') : state === 'Ready' || state === 'Streaming' ? tx('İndirme başlatıldı. Dosya tarayıcınız tarafından kaydediliyor.') : state === 'Completed' ? tx('Dosya aktarımı tamamlandı.') : tx('İndirme iptal edildi.')}
      {status.transferredBytes > 0 && tx(" · {0} aktarıldı", { "0": formatBytes(status.transferredBytes) })}
    </Notice>}
  </>
}
