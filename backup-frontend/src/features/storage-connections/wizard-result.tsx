import { ExternalLink, RefreshCw } from 'lucide-react'
import { Link } from 'react-router-dom'
import { Button } from '@/components/ui/button'
import { buttonVariants } from '@/components/ui/button-variants'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { tx, useLanguage } from '@/lib/i18n'
import { GoogleOAuthNotice } from './google-oauth-flow'
import { testMessage, testTechnical } from './labels'
import type { ConnectionOps } from './hooks'
import type { ConnectionTestResponse, ConnectionView } from './types'
import type { GoogleOAuthOutcome } from './use-google-oauth'
import { StorageFolderPicker } from './storage-folder-picker'

export function ConnectionTestFailure({ test, google }: { test: ConnectionTestResponse['test'] | undefined; google: boolean }) {
  useLanguage()
  return <ErrorNotice title={tx("Test başarısız")} what={test ? testMessage(test) : tx("Test tamamlanamadı.")}
    dataImpact={tx("Bağlantı kaydedildi ama doğrulanmadı.")} action={google ? tx("Google ile yeniden bağlanın.") : tx("Bilgileri düzeltin ya da yeniden test edin.")} technical={test ? testTechnical(test) : []} />
}

interface ResultProps {
  created: ConnectionView
  google: boolean
  ops: ConnectionOps
  googleOutcome: GoogleOAuthOutcome
  googleError: unknown
  googlePending: boolean
  onGoogle: () => void
  onFix: () => void
  storage: string
  onConnectionChange: (connection: ConnectionView) => void
}

export function WizardResult({ created, google, ops, googleOutcome, googleError, googlePending, onGoogle, onFix, storage, onConnectionChange }: ResultProps) {
  useLanguage()
  const test: ConnectionTestResponse['test'] | undefined = ops.test.data?.test
  const testing = ops.test.isPending
  const testError = Boolean(ops.test.error) && !testing
  const failed = test?.status === 'Failed' || testError
  const done = test?.status === 'Succeeded' || test?.status === 'NotTestable'
  const waiting = google && !test && !testing

  return <div className="space-y-4">
    {Boolean(googleError) && <ErrorNotice title={tx("Google yetkilendirmesi başlatılamadı")} error={googleError} scope="storageConnection" />}
    {google && googleOutcome.status === 'waiting' && <Notice tone="info" title={tx("Google penceresinde izin verin")}>{tx("İzin verildiğinde bağlantı otomatik test edilir.")}</Notice>}
    {google && googleOutcome.status === 'incomplete' && <Notice tone="warning" title={tx("Google hesabı henüz bağlanmadı")}>{tx("Bağlantı kaydedildi; izin verilene kadar listede “yetkilendirme gerekiyor” görünür. Google ile bağlan düğmesiyle yeniden deneyin. Google hesabının uygulamada test kullanıcısı olarak eklenmiş olması gerekir.")}</Notice>}
    {google && <GoogleOAuthNotice outcome={googleOutcome.status === 'connected' ? googleOutcome : { status: 'idle' }} />}
    {testing && <Notice tone="info" title={tx("Bağlantı test ediliyor…")}>{tx("Küçük bir test dosyası yazılıp okunur ve silinir; mevcut yedekleriniz değişmez.")}</Notice>}
    {test?.status === 'Succeeded' && <Notice tone="success" title={tx("Bağlantı çalışıyor")}>{testMessage(test)}</Notice>}
    {test?.status === 'NotTestable' && <Notice tone="info" title={tx("Bağlantı kaydedildi")}>{tx("Yedekleme bilgisayarı ilk yedekte denetler; sorun olursa orada görürsünüz.")}</Notice>}
    {failed && <ConnectionTestFailure test={test} google={google} />}
    {['sftp', 'smb', 'ftp'].includes(created.providerType) && test?.status === 'Succeeded' && <StorageFolderPicker connection={created} onConnectionChange={onConnectionChange} />}
    {['sftp', 'smb', 'ftp'].includes(created.providerType) && test?.status === 'NotTestable' && <p className="text-sm text-muted-foreground">{tx('Bu bağlantıya sunucudan erişilemiyor; yedek klasörü ilk yedekte belirlenir.')}</p>}
    {created.providerType === 'google-drive' && test?.status === 'Succeeded' && <p className="text-sm text-foreground">{tx('Yedekler otomatik oluşturulan {0} klasörüne yazılacak.', { '0': created.id.replaceAll('-', '') })}</p>}
    <div className="flex flex-wrap gap-2">
      {done && <Link to={storage} className={buttonVariants()}>{tx("Depolamaya dön")}</Link>}
      {google && !testing && !done && <Button disabled={googlePending || googleOutcome.status === 'waiting'} onClick={onGoogle}><ExternalLink aria-hidden="true" className="size-4" />{googlePending ? tx('Yönlendiriliyor…') : tx('Google ile bağlan')}</Button>}
      {!google && failed && !testing && <Button onClick={onFix}>{tx("Bilgileri düzelt")}</Button>}
      {!google && failed && !testing && <Button variant="outline" onClick={() => ops.test.mutate(created)}><RefreshCw aria-hidden="true" className="size-4" />{tx("Yeniden test et")}</Button>}
      {(failed || waiting) && !done && <Link to={storage} className={buttonVariants({ variant: 'ghost' })}>{tx('Depolamaya dön')}</Link>}
    </div>
  </div>
}
