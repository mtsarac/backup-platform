import { tx, useLanguage } from '@/lib/i18n'
import { useEffect, useId, useState, type FormEvent } from 'react'
import { Button } from '@/components/ui/button'
import { CheckField } from '@/components/ui/check-field'
import { Field } from '@/components/ui/field'
import { SecretField } from '@/components/ui/secret-field'
import { useSecretValue } from '@/components/ui/secret-value'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { Section } from '@/components/ui/section'
import { focusOnMount } from '@/lib/focus-on-mount'
import { transportVerdict } from './transport-verdict'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { TextInput } from '@/components/ui/text-input'
import {
  useClearEmailSecret, useClearSmsSecret, useClearWebhookSecret, useSetEmailSecret, useSetSmsSecret, useSetWebhookSecret,
  useTestWebhookTransport, useUpdateEmailTransport, useUpdateSmsTransport, useUpdateWebhookTransport,
} from './hooks'
import type { EmailSecurity, EmailTransport, SmsAuthentication, SmsTransport, WebhookAuthentication, WebhookTransport } from './types'
import { Link } from 'react-router-dom'
import { redactedEndpoint } from './redacted-endpoint'
import { platformPaths } from '@/features/platform/paths'
import { formatDateTime } from '@/lib/format'
import { StatusBadge } from '@/components/ui/status-badge'
import { TechnicalDetails, type TechnicalItem } from '@/components/ui/technical-details'
import { Select } from '@/components/ui/text-input'

const emailSecurityLabels: Record<EmailSecurity, string> = { starttls: 'STARTTLS', get implicit() { return tx("Implicit TLS") }, get none() { return tx("Şifreleme yok") } }
const smsAuthLabels: Record<SmsAuthentication, string> = { get none() { return tx("Yok") }, get bearer() { return tx("Bearer token") }, get basic() { return tx("Basic (kullanıcı + parola)") }, get header() { return tx("Özel header") } }

const when = (value: string | null) => formatDateTime(value, tx('Henüz bildirilmedi'))
const secretItems = (transport: { secretUpdatedAt: string | null; updatedAt: string | null }): TechnicalItem[] => [
  { label: tx("Gizli değerin ayarlandığı zaman"), value: when(transport.secretUpdatedAt) },
  { label: tx("Son güncelleme"), value: when(transport.updatedAt) },
]

interface OpenFormProps { onCancel: () => void; onDirtyChange: (dirty: boolean) => void }

function SecretControl({ label, transport, onSet, onClear, onDraftChange, onVersion }: {
  label: string
  onDraftChange: (typed: boolean) => void
  transport: { hasSecret: boolean }
  onSet: { mutate: (value: string, options?: { onSuccess?: (saved: { version?: string | null }) => void }) => void; isPending: boolean; error: unknown; reset: () => void }
  onClear: { mutate: (variables?: undefined, options?: { onSuccess?: (saved: { version?: string | null }) => void }) => void; isPending: boolean; error: unknown; reset: () => void }
  onVersion?: (version: string | null | undefined) => void
}) {
  useLanguage()
  const secret = useSecretValue()
  const [confirmClear, setConfirmClear] = useState(false)
  useEffect(() => onDraftChange(Boolean(secret.value)), [secret.value, onDraftChange])
  function submit(event: FormEvent) {
    event.preventDefault()
    const next = secret.take()
    onClear.reset()
    onSet.mutate(next, { onSuccess: saved => onVersion?.(saved.version) })
  }
  const error = onSet.error ?? onClear.error
  return <div className="space-y-3 border-t border-border pt-5">
    <h3 className="text-sm font-semibold text-foreground">{tx("Kimlik bilgileri")}</h3>
    <p className="text-sm text-muted-foreground">{transport.hasSecret ? tx("{0}: kayıtlı. Kayıtlı değer geri okunamaz.", { "0": label }) : tx("{0}: ayarlanmadı.", { "0": label })}</p>
    <form onSubmit={submit} className="space-y-3">
      <div className="grid items-end gap-4 sm:grid-cols-2">
        <SecretField label={tx("Yeni {0}", { "0": label })} value={secret.value} onChange={secret.set} />
        <div className="flex flex-wrap items-end gap-2">
          <Button type="submit" variant="outline" disabled={!secret.value || onSet.isPending}>{onSet.isPending ? tx('Kaydediliyor…') : tx('Ayarla')}</Button>
          {transport.hasSecret && <Button type="button" variant="outline" disabled={onClear.isPending} onClick={() => { onSet.reset(); onClear.reset(); setConfirmClear(true) }}>{tx("Temizle")}</Button>}
        </div>
      </div>
      {Boolean(error) && <ErrorNotice error={error} />}
    </form>
    <ConfirmDialog destructive open={confirmClear} onClose={() => setConfirmClear(false)} title={tx("{0} temizlensin mi?", { "0": label })}
      consequence={{
        what: tx("Kayıtlı kimlik bilgisi silinir; yeni bir değer ayarlanana kadar kimlik doğrulaması gerektiren bildirim gönderimleri başarısız olabilir."),
        who: tx("Bu kanaldan bildirim alan tüm çalışma alanları etkilenir."),
        reversible: tx("Evet. Yeni bir değer ayarlayabilirsiniz; silinen değer geri gelmez."),
      }}
      confirmLabel={tx("Gizli değeri temizle")} pending={onClear.isPending} onConfirm={() => { onClear.mutate(undefined, { onSuccess: saved => onVersion?.(saved.version) }); setConfirmClear(false) }} />
  </div>
}

const blank = (text: string) => text.trim() || null

function SaveActions({ formId, pending, disabled, onCancel }: { formId: string; pending: boolean; disabled: boolean; onCancel: () => void }) {
  useLanguage()
  return <>
    <Button type="button" variant="outline" disabled={pending} onClick={onCancel}>{tx('Vazgeç')}</Button>
    <Button type="submit" form={formId} disabled={pending || disabled}>{pending ? tx('Kaydediliyor…') : tx('Kaydet')}</Button>
  </>
}

export function EmailTransportCard({ transport, onCancel, onDirtyChange }: { transport: EmailTransport } & OpenFormProps) {
  useLanguage()
  const formId = useId()
  const save = useUpdateEmailTransport()
  const setSecret = useSetEmailSecret()
  const clearSecret = useClearEmailSecret()
  const [enabled, setEnabled] = useState(transport.enabled)
  const [version, setVersion] = useState(transport.version)
  const [host, setHost] = useState(transport.host ?? '')
  const [port, setPort] = useState(String(transport.port ?? 587))
  const [security, setSecurity] = useState<EmailSecurity>(transport.security)
  const [username, setUsername] = useState(transport.username ?? '')
  const [fromAddress, setFromAddress] = useState(transport.fromAddress ?? '')
  const [fromName, setFromName] = useState(transport.fromName ?? '')
  const portNumber = Number(port)
  const valid = host.trim() !== '' && fromAddress.trim() !== '' && Number.isInteger(portNumber) && portNumber >= 1 && portNumber <= 65535

  const [secretTyped, setSecretTyped] = useState(false)
  const dirty = secretTyped || enabled !== transport.enabled || host !== (transport.host ?? '') || port !== String(transport.port ?? 587) || security !== transport.security
    || username !== (transport.username ?? '') || fromAddress !== (transport.fromAddress ?? '') || fromName !== (transport.fromName ?? '')
  useEffect(() => onDirtyChange(dirty), [dirty, onDirtyChange])

  function submit(event: FormEvent) {
    event.preventDefault()
    if (valid) save.mutate({ enabled, host: host.trim(), port: portNumber, security, username: blank(username), fromAddress: fromAddress.trim(), fromName: blank(fromName), version }, {
      onSuccess: (saved) => {
        setHost(saved.host ?? '')
        setVersion(saved.version)
        setUsername(saved.username ?? '')
        setFromAddress(saved.fromAddress ?? '')
        setFromName(saved.fromName ?? '')
      },
    })
  }

  const status = transportVerdict(transport)
  return <Section headingRef={focusOnMount} title={tx("E-posta (SMTP)")} description={tx("Tenant e-posta bildirimleri bu SMTP sunucusu üzerinden gönderilir.")} headerClassName="flex-nowrap" actions={<><StatusBadge level={status.level}>{status.label}</StatusBadge><SaveActions formId={formId} pending={save.isPending} disabled={!valid} onCancel={onCancel} /></>}>
    <div className="space-y-6">
    <form id={formId} onSubmit={submit} noValidate className="space-y-4">
      <CheckField label={tx("E-posta aktarımı etkin")} checked={enabled} onChange={(event) => setEnabled(event.target.checked)} />
      <div className="grid gap-4 sm:grid-cols-2">
        <Field label={tx("Gönderen adresi")}>{(control) => <TextInput {...control} value={fromAddress} onChange={(event) => setFromAddress(event.target.value)} />}</Field>
        <Field label={tx("Gönderen adı")}>{(control) => <TextInput {...control} value={fromName} onChange={(event) => setFromName(event.target.value)} />}</Field>
      </div>
      <TechnicalDetails items={secretItems(transport)}>
      <div className="grid gap-4 sm:grid-cols-2">
        <Field label={tx("Sunucu")}>{(control) => <TextInput {...control} value={host} onChange={(event) => setHost(event.target.value)} />}</Field>
        <Field label={tx("Port")}>{(control) => <TextInput {...control} inputMode="numeric" value={port} aria-invalid={!Number.isInteger(portNumber) || portNumber < 1 || portNumber > 65535} onChange={(event) => setPort(event.target.value)} />}</Field>
        <Field label={tx("Güvenlik")}>{(control) => <Select {...control} value={security} onChange={(event) => setSecurity(event.target.value as EmailSecurity)}>{(Object.keys(emailSecurityLabels) as EmailSecurity[]).map((item) => <option key={item} value={item}>{emailSecurityLabels[item]}</option>)}</Select>}</Field>
        <Field label={tx("Kullanıcı adı")}>{(control) => <TextInput {...control} value={username} autoComplete="off" onChange={(event) => setUsername(event.target.value)} />}</Field>
      </div>
      <p className="text-sm text-muted-foreground">{tx("“Şifreleme yok” seçeneği kullanıcı adı/parola yapılandırıldığında reddedilir.")}</p>
      </TechnicalDetails>
      {!valid && <p className="text-sm text-muted-foreground">{tx("Kaydetmek için sunucu, geçerli bir bağlantı noktası ve gönderen adresi gerekir. Sunucu bilgileri “Teknik ayrıntılar” altındadır.")}</p>}
      {save.isError && <ErrorNotice error={save.error} />}
      {save.isSuccess && <Notice tone="success">{tx("E-posta aktarımı kaydedildi.")}</Notice>}
    </form>
    <SecretControl label={tx("SMTP parolası")} transport={transport} onSet={setSecret} onClear={clearSecret} onDraftChange={setSecretTyped} onVersion={setVersion} />
    </div>
  </Section>
}

export function SmsTransportCard({ transport, onCancel, onDirtyChange }: { transport: SmsTransport } & OpenFormProps) {
  useLanguage()
  const formId = useId()
  const save = useUpdateSmsTransport()
  const setSecret = useSetSmsSecret()
  const clearSecret = useClearSmsSecret()
  const [enabled, setEnabled] = useState(transport.enabled)
  const [version, setVersion] = useState(transport.version)
  const [endpoint, setEndpoint] = useState(transport.endpoint ?? '')
  const [authentication, setAuthentication] = useState<SmsAuthentication>(transport.authentication)
  const [username, setUsername] = useState(transport.username ?? '')
  const [headerName, setHeaderName] = useState(transport.headerName ?? '')
  const [sender, setSender] = useState(transport.sender ?? '')

  const [secretTyped, setSecretTyped] = useState(false)
  const dirty = secretTyped || enabled !== transport.enabled || endpoint !== (transport.endpoint ?? '') || authentication !== transport.authentication
    || username !== (transport.username ?? '') || headerName !== (transport.headerName ?? '') || sender !== (transport.sender ?? '')
  useEffect(() => onDirtyChange(dirty), [dirty, onDirtyChange])

  function submit(event: FormEvent) {
    event.preventDefault()
    if (!endpoint.trim()) return
    save.mutate({
      enabled, provider: 'generic-http', endpoint: endpoint.trim(), authentication,
      username: authentication === 'basic' ? blank(username) : null, headerName: authentication === 'header' ? blank(headerName) : null, sender: blank(sender), version,
    }, {
      onSuccess: (saved) => {
        setEndpoint(saved.endpoint ?? '')
        setVersion(saved.version)
        setUsername(saved.username ?? '')
        setHeaderName(saved.headerName ?? '')
        setSender(saved.sender ?? '')
      },
    })
  }

  const status = transportVerdict(transport)
  return <Section headingRef={focusOnMount} title={tx("SMS ağ geçidi")} description={tx("Tenant SMS bildirimlerinin platform genelindeki gönderim ayarları.")} headerClassName="flex-nowrap" actions={<><StatusBadge level={status.level}>{status.label}</StatusBadge><SaveActions formId={formId} pending={save.isPending} disabled={!endpoint.trim()} onCancel={onCancel} /></>}>
    <div className="space-y-6">
    <Notice tone="warning" title={tx("UYGULANDI - DOĞRULANMADI")}>{tx("Yalnızca genel bir HTTP JSON bağdaştırıcısı uygulandı; hiçbir gerçek SMS sağlayıcısına karşı doğrulanmadı. Canlıya almadan önce kendi sağlayıcınızla deneyin.")}</Notice>
    <form id={formId} onSubmit={submit} noValidate className="space-y-4">
      <CheckField label={tx("SMS aktarımı etkin")} checked={enabled} onChange={(event) => setEnabled(event.target.checked)} />
      <Field label={tx("Gönderen")}>{(control) => <TextInput {...control} value={sender} onChange={(event) => setSender(event.target.value)} />}</Field>
      <TechnicalDetails items={secretItems(transport)}>
      <div className="grid gap-4 sm:grid-cols-2">
        <Field label={tx("Sağlayıcı")}>{(control) => <TextInput {...control} value="generic-http" disabled readOnly />}</Field>
        <Field label={tx("Uç nokta (https://…)")}>{(control) => <TextInput {...control} value={endpoint} onChange={(event) => setEndpoint(event.target.value)} />}</Field>
        <Field label={tx("Kimlik doğrulama")}>{(control) => <Select {...control} value={authentication} onChange={(event) => setAuthentication(event.target.value as SmsAuthentication)}>{(Object.keys(smsAuthLabels) as SmsAuthentication[]).map((item) => <option key={item} value={item}>{smsAuthLabels[item]}</option>)}</Select>}</Field>
        {authentication === 'basic' && <Field label={tx("Kullanıcı adı")}>{(control) => <TextInput {...control} value={username} autoComplete="off" onChange={(event) => setUsername(event.target.value)} />}</Field>}
        {authentication === 'header' && <Field label={tx("Header adı")}>{(control) => <TextInput {...control} value={headerName} onChange={(event) => setHeaderName(event.target.value)} />}</Field>}
      </div>
      </TechnicalDetails>
      {!endpoint.trim() && <p className="text-sm text-muted-foreground">{tx("Kaydetmek için uç nokta gerekir. Uç nokta “Teknik ayrıntılar” altındadır.")}</p>}
      {save.isError && <ErrorNotice error={save.error} />}
      {save.isSuccess && <Notice tone="success">{tx("SMS aktarımı kaydedildi.")}</Notice>}
    </form>
    {authentication !== 'none' && <SecretControl label={authentication === 'bearer' ? tx('Bearer token') : authentication === 'basic' ? tx('Parola') : tx('Header değeri')} transport={transport} onSet={setSecret} onClear={clearSecret} onDraftChange={setSecretTyped} onVersion={setVersion} />}
    </div>
  </Section>
}

const webhookAuthLabels: Record<WebhookAuthentication, string> = { get none() { return tx("Yok") }, get bearer() { return tx("Bearer token") }, get hmac() { return tx("HMAC imza") } }

export function WebhookTransportCard({ transport, onCancel, onDirtyChange }: { transport: WebhookTransport } & OpenFormProps) {
  useLanguage()
  const formId = useId()
  const save = useUpdateWebhookTransport()
  const setSecret = useSetWebhookSecret()
  const clearSecret = useClearWebhookSecret()
  const test = useTestWebhookTransport()
  const [enabled, setEnabled] = useState(transport.enabled)
  const [version, setVersion] = useState(transport.version)
  const [endpoint, setEndpoint] = useState(transport.endpoint ?? '')
  const [authentication, setAuthentication] = useState<WebhookAuthentication>(transport.authentication)
  const [secretTyped, setSecretTyped] = useState(false)
  const [tested, setTested] = useState<{ target: string; at: string } | null>(null)

  const trimmed = endpoint.trim()
  let endpointError: string | null = null
  if (enabled && !trimmed) endpointError = tx('Etkinleştirmek için bir HTTPS adresi girin.')
  else if (trimmed && (!/^https:\/\//.test(trimmed) || !URL.canParse(trimmed))) endpointError = tx('Adres https:// ile başlamalı ve geçerli olmalı.')

  const dirty = secretTyped || enabled !== transport.enabled || trimmed !== (transport.endpoint ?? '') || authentication !== transport.authentication
  useEffect(() => onDirtyChange(dirty), [dirty, onDirtyChange])

  function submit(event: FormEvent) {
    event.preventDefault()
    if (endpointError) return
    save.mutate({ enabled, endpoint: trimmed, authentication, version }, { onSuccess: (saved) => { setEndpoint(saved.endpoint ?? ''); setVersion(saved.version) } })
  }

  function sendTest() {
    test.mutate(undefined, { onSuccess: () => setTested({ target: redactedEndpoint(transport.endpoint), at: new Date().toISOString() }) })
  }

  const status = transportVerdict(transport)
  return <Section headingRef={focusOnMount} title={tx("Webhook")} description={tx("Platform uyarıları bu adrese gönderilir. Gizli değer asla gösterilmez.")} headerClassName="flex-nowrap" actions={<><StatusBadge level={status.level}>{status.label}</StatusBadge><SaveActions formId={formId} pending={save.isPending} disabled={Boolean(endpointError)} onCancel={onCancel} /></>}>
    <div className="space-y-3">
      <form id={formId} onSubmit={submit} noValidate className="space-y-3">
        <CheckField label={tx("Webhook aktarımı etkin")} checked={enabled} onChange={(event) => setEnabled(event.target.checked)} />
        <Field label={tx("Uç nokta (https://…)")} error={endpointError}>
          {(control) => <TextInput {...control} value={endpoint} autoComplete="off" onChange={(event) => setEndpoint(event.target.value)} />}
        </Field>
        <Field label={tx("Kimlik doğrulama")}>{(control) => <Select {...control} value={authentication} onChange={(event) => setAuthentication(event.target.value as WebhookAuthentication)}>{(Object.keys(webhookAuthLabels) as WebhookAuthentication[]).map((item) => <option key={item} value={item}>{webhookAuthLabels[item]}</option>)}</Select>}</Field>
        <TechnicalDetails items={secretItems(transport)} />
        {save.isError && <ErrorNotice error={save.error} />}
      </form>
      <div className="space-y-2">
        <Button type="button" variant="outline" disabled={!transport.configured || dirty || test.isPending} onClick={sendTest}>{test.isPending ? tx('Gönderiliyor…') : tx('Deneme gönder')}</Button>
        {test.error && <ErrorNotice error={test.error} />}
        {tested && <Notice tone="info" title={tx('Deneme sıraya alındı')}>
          {tx('Hedef: {0} · Saat: {1}. Ulaşmazsa', { '0': tested.target, '1': formatDateTime(tested.at) })} <Link to={platformPaths.failedDeliveries} className="underline">{tx('Başarısız gönderimler')}</Link> {tx('sayfasında görünür.')}
        </Notice>}
      </div>
      {authentication !== 'none' && <SecretControl label={tx('Webhook gizli değeri')} transport={transport} onSet={setSecret} onClear={clearSecret} onDraftChange={setSecretTyped} onVersion={setVersion} />}
    </div>
  </Section>
}
