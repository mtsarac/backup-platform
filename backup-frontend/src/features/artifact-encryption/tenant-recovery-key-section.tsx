import { tx, useLanguage } from '@/lib/i18n'
import { useState } from 'react'
import { cn } from '@/lib/utils'
import { DisclosureChevron, disclosureTriggerClass } from '@/components/ui/disclosure'
import { Button } from '@/components/ui/button'
import { Checkbox } from '@/components/ui/checkbox'
import { Field } from '@/components/ui/field'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { Fact, Facts, Section } from '@/components/ui/section'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { TextInput, TextArea } from '@/components/ui/text-input'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { useTenantRecoveryKeyActions } from './hooks'
import type { TenantEncryption } from './types'
import { formatDateTime } from '@/lib/format'
import { TechnicalDetails } from '@/components/ui/technical-details'
import { KeyId } from './presentation'
import { RECOVERY_PRIVATE_KEY_FILE, RecoveryKeyCryptoUnavailableError, downloadPrivateKey, generateRecoveryKeyPair, keyIdFromPrivatePem, type RecoveryKeyPair } from './recovery-key'

function publicKeyError(value: string) {
  if (/PRIVATE KEY/i.test(value)) return tx('Özel anahtar kabul edilmez. Yalnızca genel anahtarı girin; özel anahtar sizde kalmalıdır.')
  if (!/^-----BEGIN PUBLIC KEY-----\s+[A-Za-z0-9+/=\s]+-----END PUBLIC KEY-----$/.test(value.trim())) return tx('Yalnızca PEM biçiminde bir genel anahtar yükleyin veya yapıştırın.')
  return ''
}

type TestState = 'idle' | 'checking' | 'match' | 'mismatch' | 'error'

export function TenantKeysSection({ tenantId, tenantName, encryption, platformView = false }: { tenantId: string; tenantName: string; encryption: TenantEncryption; platformView?: boolean }) {
  useLanguage()
  const large = useLargeScreen()
  const { set, remove } = useTenantRecoveryKeyActions(tenantId)
  const [pem, setPem] = useState('')
  const [pemError, setPemError] = useState('')
  const [removing, setRemoving] = useState(false)
  const [advancedOpen, setAdvancedOpen] = useState(false)
  const [creating, setCreating] = useState(false)
  const [generating, setGenerating] = useState(false)
  const [generated, setGenerated] = useState<RecoveryKeyPair | null>(null)
  const [downloaded, setDownloaded] = useState(false)
  const [cancelled, setCancelled] = useState(false)
  const [safekept, setSafekept] = useState(false)
  const [generateError, setGenerateError] = useState<unknown>(null)
  const [saved, setSaved] = useState(false)
  const [testState, setTestState] = useState<TestState>('idle')
  const { platformRecovery, tenantRecovery, wrapKey } = encryption

  function resetCreate() {
    setGenerated(null)
    setDownloaded(false)
    setCancelled(false)
    setSafekept(false)
    setGenerateError(null)
  }

  async function createAndDownload() {
    resetCreate()
    setGenerating(true)
    try {
      const { pair, privatePem } = await generateRecoveryKeyPair()
      if (await downloadPrivateKey(privatePem)) {
        setGenerated(pair)
        setDownloaded(true)
      } else setCancelled(true)
    } catch (error) {
      setGenerateError(error)
    } finally {
      setGenerating(false)
    }
  }

  async function testDownloadedKey(file: File) {
    setTestState('checking')
    try {
      const keyId = await keyIdFromPrivatePem(await file.text())
      setTestState(keyId === tenantRecovery?.keyId ? 'match' : 'mismatch')
    } catch {
      setTestState('error')
    }
  }

  function submit() {
    setSaved(false)
    const error = publicKeyError(pem)
    setPemError(error)
    if (error) { setPem(''); return }
    set.mutate(pem.trim(), { onSuccess: () => { setPem(''); setSaved(true) } })
  }

  const generateErrorMessage = generateError instanceof RecoveryKeyCryptoUnavailableError
    ? tx('Tarayıcınız güvenli anahtar oluşturmayı desteklemiyor. Güncel bir tarayıcı kullanın veya Gelişmiş bölümünden genel anahtarınızı yükleyin.')
    : cancelled
      ? tx('Özel anahtar indirilmedi. Etkinleştirmek için önce özel anahtarı indirin; hiçbir anahtar etkinleştirilmedi.')
      : generateError
        ? tx('Anahtar oluşturulamadı. Tekrar deneyin; hiçbir anahtar etkinleştirilmedi.')
        : ''

  return <>
    <Section title={platformView ? tx("Çalışma alanı yedeklerinin şifreleme koruması") : tx("Yedeklerinizin şifreleme koruması")} description={tx("Bu durum şifreli yedeklerin anahtar korumasını gösterir; tüm yedeklerin şifreli olduğu anlamına gelmez.")} className="rounded-lg border border-border bg-card p-6">
      <div className="space-y-4">
        <p className="max-w-3xl text-sm text-foreground">{tx("Kurtarma anahtarı, şifreli yedeklerinizi platformun anahtarı olmadan açabilmeniz için oluşturduğunuz anahtar çiftidir. Özel anahtar yalnızca sizde kalır; sunucu yalnızca genel anahtarı saklar. Özel anahtarı kaybederseniz, bu anahtarla korunan yedeklerinizi platform dahil kimse geri getiremez.")}</p>
        {platformView ? <>
          <Notice tone={wrapKey?.state === 'Retired' ? 'warning' : wrapKey ? 'success' : 'info'}>
            {wrapKey?.state === 'Retired' ? tx('Şifreli yedekler için anahtar desteği gerekiyor') : wrapKey ? tx('Çalışma alanının şifreli yedekleri korunuyor') : tx('Henüz şifreli yedek oluşturulmadı')}
          </Notice>
          <Facts>
            <Fact label={tx("Çalışma alanı kurtarma anahtarı")}>{tenantRecovery ? tx('Kurtarma anahtarı eklenmiş') : tx('Kurtarma anahtarı eklenmemiş')}</Fact>
            {platformRecovery.configured && <Fact label={tx("Platform kurtarma anahtarı")}>{tx('Platform kurtarma anahtarı hazır')}</Fact>}
          </Facts>
          {!platformRecovery.configured && <Notice tone="warning">{tx("Platform kurtarma anahtarı yapılandırılmamış: yeni şifreli yedekler yalnızca uygulamanın anahtarıyla ve varsa çalışma alanının kurtarma anahtarıyla açılabilir. Uygulamanın anahtarı kaybolursa bu dosyalar açılamayabilir.")}</Notice>}
        </> : tenantRecovery
          ? <Notice tone="success">{tx('Kurtarma anahtarınız eklenmiş.')}</Notice>
          : <Notice tone="warning">{tx('Kendi kurtarma anahtarınız yok.')}</Notice>}
        <TechnicalDetails items={[
          ...(wrapKey && !platformView ? [
            { label: tx('Yedekleme anahtarı kimliği'), value: wrapKey.keyId },
            { label: tx('Yedekleme anahtarı sürümü'), value: String(wrapKey.version) },
            { label: tx('Yedekleme anahtarı durumu'), value: wrapKey.state },
          ] : []),
          ...(platformRecovery.keyId ? [
            { label: tx('Platform kurtarma anahtarı kimliği'), value: platformRecovery.keyId },
            { label: tx('Platform kurtarma anahtarı sürümü'), value: String(platformRecovery.keyVersion) },
          ] : []),
          ...(tenantRecovery ? [
            { label: platformView ? tx('Kurtarma anahtarı kimliği') : tx('Kurtarma anahtarınızın kimliği'), value: tenantRecovery.keyId },
            { label: platformView ? tx('Kurtarma anahtarı sürümü') : tx('Kurtarma anahtarınızın sürümü'), value: String(tenantRecovery.keyVersion) },
            { label: tx('Kurtarma anahtarının eklenme zamanı'), value: formatDateTime(tenantRecovery.createdAt) },
          ] : []),
        ]} />
      </div>
    </Section>

    {large && <Section title={platformView ? tx("Çalışma alanı kurtarma anahtarı") : tx("Kendi kurtarma anahtarınız")} className="rounded-lg border border-border bg-card p-6"
      description={platformView ? tx("Genel anahtar yalnızca bundan sonra oluşturulan şifreli yedeklere eklenir; eski dosyalar değişmez.") : tx("Genel anahtarınız yalnızca bundan sonra oluşturulan şifreli yedeklere eklenir; eski dosyalar değişmez.")}
      actions={tenantRecovery && <Button variant="outline" onClick={() => { remove.reset(); setRemoving(true) }}>{tx("Anahtarı kaldır")}</Button>}>
      <div className="space-y-4">
        {saved && <Notice tone="success">{platformView ? tx("Kurtarma anahtarı kaydedildi. Sonraki şifreli yedeklere eklenir.") : tx("Kurtarma anahtarınız kaydedildi. Sonraki şifreli yedeklere eklenir.")}</Notice>}
        {!creating && <Button onClick={() => { resetCreate(); setCreating(true) }}>{tenantRecovery ? tx("Yeni anahtar oluştur") : tx("Kurtarma anahtarı oluştur")}</Button>}
        {creating && <div className="max-w-2xl space-y-4">
          <p className="text-sm text-foreground">{tx("Anahtar çifti tarayıcınızda oluşturulur ve özel anahtar cihazınıza indirilir. Sunucuya yalnızca genel anahtar gönderilir.")}</p>
          <Button onClick={createAndDownload} disabled={generating}>{generating ? tx('Anahtar oluşturuluyor…') : tx('Anahtar çiftini oluştur ve indir')}</Button>
          {generateErrorMessage && <ErrorNotice what={generateErrorMessage} dataImpact={tx('Hiçbir anahtar etkinleştirilmedi.')} technical={[]} />}
          {downloaded && generated && <>
            <Notice tone="info">{tx("Özel anahtar indirildi: {file}. Dosyayı güvenli bir yerde saklayın; kaybederseniz yedeklerinizi geri getiremezsiniz.", { file: RECOVERY_PRIVATE_KEY_FILE })}</Notice>
            <Facts columns={2}>
              <Fact label={tx('Genel anahtar kimliği')}><KeyId value={generated.keyId} /></Fact>
              <Fact label={tx('Sunucuya gönderilecek')}>{tx('Yalnızca genel anahtar')}</Fact>
            </Facts>
            <label className="flex items-start gap-3 text-sm text-foreground">
              <Checkbox className="mt-[calc((1lh-var(--control-target))/2)]" checked={safekept} onCheckedChange={value => setSafekept(value === true)} />
              <span>{tx("Özel anahtarı güvenli bir yerde sakladım; kaybedersem bu anahtarla korunan yedekleri geri getiremeyeceğimi anladım.")}</span>
            </label>
            <Button disabled={!safekept || set.isPending} onClick={() => {
              set.mutate(generated.publicPem, {
                onSuccess: () => { setSaved(true); setCreating(false); setTestState('idle') },
              })
            }}>{set.isPending ? tx('Etkinleştiriliyor…') : tx('Kurtarma anahtarını etkinleştir')}</Button>
            {set.error && <ErrorNotice error={set.error} />}
          </>}
        </div>}
        {tenantRecovery && <div className="max-w-2xl space-y-3 border-t border-border pt-4">
          <div className="space-y-1">
            <h3 className="text-sm font-medium text-foreground">{tx("Kurtarma testi")}</h3>
            <p className="text-sm text-muted-foreground">{tx("İndirdiğiniz özel anahtar dosyasını seçin. Dosya yalnızca tarayıcınızda kontrol edilir; sunucuya gönderilmez.")}</p>
          </div>
          <Field label={tx('İndirdiğiniz özel anahtar dosyası')}>
            {control => <TextInput {...control} type="file" accept=".pem,text/plain" onChange={event => {
              const file = event.target.files?.[0]
              event.target.value = ''
              if (file) void testDownloadedKey(file)
            }} />}
          </Field>
          {testState === 'checking' && <Notice tone="info">{tx('Özel anahtar kontrol ediliyor…')}</Notice>}
          {testState === 'match' && <Notice tone="success">{tx("Özel anahtarınız kayıtlı genel anahtarla eşleşiyor. Bu yedekleri kurtarmak için kullanılabilir.")}</Notice>}
          {testState === 'mismatch' && <ErrorNotice what={tx("Bu dosya kayıtlı kurtarma anahtarıyla eşleşmiyor.")} action={tx('Kurtarma için doğru özel anahtarı seçin.')} technical={[]} />}
          {testState === 'error' && <ErrorNotice what={tx("Dosya okunamadı.")} action={tx('İndirdiğiniz PEM dosyasını yeniden seçin.')} technical={[]} />}
        </div>}
      </div>
    </Section>}

    {large && <Section className="rounded-lg border border-border bg-card p-6">
      <details open={advancedOpen} className="group text-sm">
        <summary onClick={event => { event.preventDefault(); setAdvancedOpen(open => !open) }} className={cn(disclosureTriggerClass, 'list-none group-open:text-foreground [&::-webkit-details-marker]:hidden')}><DisclosureChevron className="group-open:rotate-90" />{tx('Gelişmiş')}</summary>
        <p className="pt-2 text-sm text-muted-foreground">{tx("Anahtar çiftini başka bir araçla oluşturduysanız genel anahtarı buradan yükleyebilirsiniz. Özel anahtarınızı asla yüklemeyin.")}</p>
        <form className="space-y-3 pt-3" onSubmit={event => { event.preventDefault(); if (!set.isPending && pem.trim()) submit() }}>
          <Field label={tx('Genel anahtar dosyası')} hint={tx('Yalnızca genel anahtar dosyasını seçin; özel anahtarınızı yüklemeyin.')}>
            {control => <TextInput {...control} type="file" accept=".pem,.pub,text/plain" disabled={set.isPending} onChange={event => {
              const file = event.target.files?.[0]
              event.target.value = ''
              if (!file) return
              setSaved(false)
              setPem('')
              setPemError('')
              const reader = new FileReader()
              reader.onload = () => {
                const value = String(reader.result ?? '')
                const error = publicKeyError(value)
                setPemError(error)
                setPem(error ? '' : value.trim())
              }
              reader.onerror = () => setPemError(tx('Dosya okunamadı. Genel anahtar dosyasını yeniden seçin.'))
              reader.readAsText(file)
            }} />}
          </Field>
          <Field label={tx("Genel anahtar (PEM)")} hint={tx("“-----BEGIN PUBLIC KEY-----” ile başlayan RSA genel anahtarı, en az 4096 bit. Özel anahtar girmeyin.")} error={pemError} required>
            {control => <TextArea {...control} className="font-mono text-sm" rows={6} required disabled={set.isPending} spellCheck={false} autoComplete="off" value={pem} onChange={event => { setSaved(false); setPemError(''); setPem(event.target.value) }} />}
          </Field>
          {set.error && <ErrorNotice error={set.error} />}
          <Button type="submit" disabled={set.isPending || !pem.trim()}>{set.isPending ? tx('Kaydediliyor…') : tenantRecovery ? tx('Anahtarı değiştir') : tx('Anahtarı kaydet')}</Button>
        </form>
      </details>
    </Section>}

    <ConfirmDialog destructive={false} open={removing} onClose={() => setRemoving(false)} name={tenantName} title={platformView ? tx("Kurtarma anahtarı kaldırılsın mı?") : tx("Kurtarma anahtarınız kaldırılsın mı?")}
      consequence={{
        what: platformView ? tx("Sonraki şifreli yedeklere bu kurtarma anahtarı eklenmez. Bu yeni yedekler özel anahtarla kurtarılamaz.") : tx("Sonraki şifreli yedeklere bu kurtarma anahtarı eklenmez. Kendi özel anahtarınızla acil kurtarma yolunuz bu yeni yedeklerde kullanılamaz."),
        who: platformView ? tx("Yalnızca bundan sonra alınacak yedekler etkilenir; mevcut dosyalardaki kayıt değişmez ve özel anahtarla açılabilir.") : tx("Yalnızca bundan sonra alınacak yedekler etkilenir; mevcut dosyalardaki kayıt değişmez ve özel anahtarınız onları açmaya devam eder."),
        reversible: tx("Evet. Aynı genel anahtarı yeniden yükleyerek tekrar ekleyebilirsiniz."),
      }}
      confirmLabel={tx("Kaldır")} pending={remove.isPending} error={remove.error}
      onConfirm={() => remove.mutate(undefined, { onSuccess: () => setRemoving(false) })} />
  </>
}
