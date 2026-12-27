import { tx, useLanguage } from '@/lib/i18n'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { formatBytes } from '@/lib/format'
import { DirectDownloadButton } from './direct-download-button'
import type { DownloadFlow } from './use-download-flow'

export function DownloadFlowStatus({ flow, unsafeAction = tx('Yeni bir indirme başlatın.'), hideError = false, onRetry }: { flow: DownloadFlow; unsafeAction?: string; hideError?: boolean; onRetry?: () => void }) {
  useLanguage()
  const { session, direct, status, state, unsafe, error } = flow
  return <>
    {unsafe && <ErrorNotice what={tx("İndirme bağlantısı güvenli değil.")} action={unsafeAction} onRetry={onRetry} />}
    {error && !hideError ? <ErrorNotice error={error} onRetry={onRetry} /> : null}
    {direct && session && <DirectDownloadButton key={session.sessionId} session={session} onFinished={flow.forget} />}
    {session && !unsafe && !status && !error && <p role="status" className="text-sm text-muted-foreground">{tx("İndirme hazırlanıyor…")}</p>}
    {status && state === 'Failed' && <ErrorNotice title={tx("İndirme başarısız")} failureCode={status.failureCode} onRetry={onRetry} />}
    {status && state !== 'Failed' && <Notice tone={state === 'Completed' ? 'success' : 'info'}>
      {state === 'Preparing' ? tx('İndirme hazırlanıyor…') : state === 'Ready' || state === 'Streaming' ? tx('İndirme başlatıldı. Dosya tarayıcınız tarafından kaydediliyor.') : state === 'Completed' ? tx('Dosya aktarımı tamamlandı.') : tx('İndirme iptal edildi.')}
      {status.transferredBytes > 0 && tx(" · {0} aktarıldı", { "0": formatBytes(status.transferredBytes) })}
    </Notice>}
  </>
}
