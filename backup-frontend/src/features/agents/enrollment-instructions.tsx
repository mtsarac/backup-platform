import { tx, useLanguage } from '@/lib/i18n'
import { Button } from '@/components/ui/button'
import { CopyButton } from '@/components/ui/copy-button'
import { Disclosure } from '@/components/ui/disclosure'
import { Field } from '@/components/ui/field'
import { ErrorNotice } from '@/components/ui/notice'
import { TechnicalDetails } from '@/components/ui/technical-details'
import { TextArea } from '@/components/ui/text-input'
import { formatDateTime } from '@/lib/format'
import type { ErrorDescription } from '@/lib/api/failure-messages'
import type { AgentPlatform } from './enrollment-commands'
import type { AgentDistribution } from './types'

export type EnrollmentPhase = 'Waiting' | 'Checking' | 'Enrolled' | 'Connecting' | 'Online' | 'Expired' | 'Revoked' | 'Consumed'

const phaseLabel = (phase: EnrollmentPhase) => ({ Waiting: tx('Komutun çalıştırılması bekleniyor'), Checking: tx('Kayıt anahtarı gizlendi; kayıt durumu doğrulanıyor'), Enrolled: tx('Kayıt tamamlandı'), Connecting: tx('Bilgisayar bağlanıyor'), Online: tx('Çevrimiçi. Kurulum tamamlandı.'), Expired: tx('Kayıt anahtarının süresi doldu'), Revoked: tx('Kayıt anahtarı iptal edildi'), Consumed: tx('Kayıt anahtarı kullanıldı; bilgisayar bilgisi bulunamadı') })[phase]

export function EnrollmentPhaseStatus({ phase, className = 'font-medium text-foreground' }: { phase: EnrollmentPhase; className?: string }) {
  return <p role="status" className={className}>{phaseLabel(phase)}</p>
}

interface EnrollmentInstructionsProps {
  phase: EnrollmentPhase
  error?: ErrorDescription | null
  paused: boolean
  onRetry: () => void
  slow?: boolean
  onNewCommand?: () => void
  newCommandDisabled?: boolean
  platform: AgentPlatform
  server: string
  distribution: AgentDistribution | undefined
  secret: string
  command: string
  expiresAt: string
}

export function EnrollmentInstructions({ phase, error, paused, onRetry, slow = false, onNewCommand, newCommandDisabled, platform, server, distribution, secret, command, expiresAt }: EnrollmentInstructionsProps) {
  useLanguage()
  const ended = phase === 'Expired' || phase === 'Revoked' || phase === 'Consumed'
  return <>
    <EnrollmentPhaseStatus phase={phase} />
    {phase === 'Waiting' && <p className="text-sm text-muted-foreground">{tx('Komutu hedef bilgisayarda çalıştırın. Kayıt ve ilk bağlantı bekleniyor; bu sayfayı açık bırakın.')}</p>}
    {ended && <p className="text-sm text-muted-foreground">{tx('Kayıt tamamlanmadı. Kayıt anahtarı tek kullanımlıktır ve kurtarılamaz; yeni bir anahtar üretin ve komutu yeniden çalıştırın. Bilgisayarda yarım kalan bir kurulum varsa önce kaldırın.')}</p>}
    {slow && !ended && phase !== 'Online' && <p className="text-sm text-muted-foreground">{tx('Beklenenden uzun sürüyor. Komutun bilgisayarda hata vermeden bittiğinden ve bilgisayarın bu sunucuya erişebildiğinden emin olun; bu sayfa beklemeye devam eder.')}</p>}
    {ended && onNewCommand && <Button type="button" variant="outline" disabled={newCommandDisabled} onClick={onNewCommand}>{tx('Yeni komut oluştur')}</Button>}
    {paused && <Button type="button" variant="outline" onClick={onRetry}>{tx('Takibi tekrar dene')}</Button>}
    {error && <ErrorNotice {...error} />}
    {secret && command && <div className="space-y-3">
      <p className="text-sm text-muted-foreground">{platform === 'Windows' ? tx('Hedef bilgisayarda PowerShell’i yönetici olarak açın.') : tx('Hedef bilgisayarda yönetici (sudo) yetkisi olan bir terminal açın. Kurulum bir sistem hizmeti oluşturur.')}</p>
      <p className="text-sm text-muted-foreground">{tx("Bu bilgisayarda zaten bir ajan kuruluysa komut çalışmaz; önce mevcut ajanı kaldırın.")}</p>
      <Field label={tx('Tek kullanımlık kurulum komutu')}>{control => <TextArea {...control} readOnly rows={4} value={command} className="resize-none break-all font-mono text-sm" />}</Field>
      <CopyButton value={command} label={tx('Kurulum komutunu kopyala')} />
      <p className="text-sm text-muted-foreground">{tx('Bu anahtar tek kullanımlıktır ve süresi dolar.')} {tx('Anahtarı paylaşmayın; günlüklere, ayar dosyalarına veya komut geçmişine kaydetmeyin. Kapatıldıktan sonra tekrar gösterilmez.')} {tx('Son kullanma:')} {formatDateTime(expiresAt, tx('Henüz bildirilmedi'))}</p>
    </div>}
    {secret && <Disclosure title={tx('Başka yollarla kur')}>
      <div className="space-y-2">
        <Field label={tx('Tek kullanımlık kayıt anahtarı')}>{control => <TextArea {...control} readOnly value={secret} rows={2} />}</Field>
        <CopyButton value={secret} label={tx('Kayıt anahtarını kopyala')} />
        {platform === 'Windows' && (distribution?.packages['win-x64-setup']
          ? <div className="space-y-1">
            <p><a className="text-primary underline" href={`${server}/api/agent-dist/packages/win-x64-setup`} download>{tx('Kurulum sihirbazını indir (.exe)')}</a></p>
            <p className="text-muted-foreground">{tx('Sihirbaz yalnızca yukarıdaki anahtarı ve bilgisayarın adını sorar.')} {tx('Program henüz dijital olarak imzalı olmadığından Windows SmartScreen bir uyarı gösterebilir; “Ek bilgi” ve “Yine de çalıştır” ile devam edin.')}</p>
          </div>
          : <p className="text-muted-foreground">{tx('Windows kurulum sihirbazı (.exe) yayımlanmamış.')} {tx('Şimdilik yukarıdaki PowerShell komutunu ya da aşağıdaki script ve zip paketini kullanın.')}</p>)}
        <p><a className="text-primary underline" href={`${server}/api/agent-dist/${platform === 'Windows' ? 'install.ps1' : 'install-agent.sh'}`} download>{tx('Kurulum scriptini indir')}</a></p>
        <p><a className="text-primary underline" href={`${server}/api/agent-dist/packages/${platform === 'Windows' ? 'win-x64' : 'linux-x64'}`} download>{platform === 'Windows' ? tx('Windows zip paketini indir') : tx('Linux tar.gz paketini indir')}</a></p>
      </div>
    </Disclosure>}
    <TechnicalDetails items={[]}><p>{tx('Sunucunun TLS sertifikası hedef bilgisayarda güvenilir olmalıdır. Sertifika doğrulamasını asla devre dışı bırakmayın.')}</p></TechnicalDetails>
  </>
}
