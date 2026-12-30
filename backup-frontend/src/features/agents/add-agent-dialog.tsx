import { useEffect, useRef, useState } from 'react'
import { Select, TextInput } from '@/components/ui/text-input'
import { useQueryClient } from '@tanstack/react-query'
import { Card } from '@/components/ui/card'
import { Button } from '@/components/ui/button'
import { Field } from '@/components/ui/field'
import { ErrorNotice } from '@/components/ui/notice'
import { Fact, Facts } from '@/components/ui/section'
import { Stepper } from '@/components/ui/stepper'
import { Dialog, DialogBody, DialogFooter, DialogHeader, DialogPopup } from '@/components/ui/dialog-parts'
import { WizardFooter } from '@/components/ui/wizard-footer'
import { TechnicalDetails } from '@/components/ui/technical-details'
import { useLanguage, tx } from '@/lib/i18n'
import { type ErrorDescription, describeError } from '@/lib/api/failure-messages'
import { createEnrollmentToken, getAgentDistribution, getEnrollmentTokenStatus, revokeEnrollmentToken } from './api'
import { agentQueryKeys } from './hooks'
import type { AgentDistribution } from './types'
import { enrollmentCommands, httpsServerOrigin } from './enrollment-commands'
import type { AgentPlatform } from './enrollment-commands'
import { useEnrollmentMonitor } from './use-enrollment-monitor'
import { DesktopRequiredError, isLargeScreen } from '@/lib/desktop-only'
import { EnrollmentInstructions, EnrollmentPhaseStatus } from './enrollment-instructions'

export function AddAgentDialog({ tenantId, onClose, onCreated }: { tenantId: string; onClose: () => void; onCreated?: () => void }) {
  const { language } = useLanguage()
  const client = useQueryClient()
  const [platform, setPlatform] = useState<AgentPlatform>('Windows')
  const [distribution, setDistribution] = useState<AgentDistribution | null>(null)
  const server = httpsServerOrigin(distribution?.serverUrl ?? '')
  const [distributionError, setDistributionError] = useState<ErrorDescription | null>(null)
  const [name, setName] = useState('')
  const [ticket, setTicket] = useState<{ tokenId: string; expiresAt: string } | null>(null)
  const [secret, setSecret] = useState('')
  const [pending, setPending] = useState(false)
  const [error, setError] = useState<ErrorDescription | null>(null)
  const request = useRef<AbortController | null>(null)
  const nameRef = useRef<HTMLInputElement>(null)
  const [step, setStep] = useState<'computer' | 'install'>('computer')
  const monitor = useEnrollmentMonitor(tenantId, ticket, () => setSecret(''))
  useEffect(() => () => { request.current?.abort() }, [])
  useEffect(() => {
    const controller = new AbortController()
    void getAgentDistribution(controller.signal).then(result => {
      if (!controller.signal.aborted) setDistribution(result)
    }).catch(cause => { if (!controller.signal.aborted) setDistributionError(describeError(cause)) })
    return () => controller.abort()
  }, [])
  useEffect(() => {
    if (monitor.phase === 'Online') {
      void client.invalidateQueries({ queryKey: agentQueryKeys.all(tenantId) })
      void client.invalidateQueries({ queryKey: ['tenant', tenantId, 'dashboard'] })
    }
  }, [monitor.phase, client, tenantId])
  function close() { request.current?.abort(); setSecret(''); setTicket(null); onClose() }
  async function create() {
    if (pending || !server || !name.trim() || !distribution?.packages[platform === 'Windows' ? 'win-x64' : 'linux-x64']) return
    if (!isLargeScreen()) { setError(describeError(new DesktopRequiredError())); return }
    const controller = new AbortController()
    request.current = controller
    setPending(true); setError(null); setSecret('')
    try {
      if (ticket) {
        const status = await getEnrollmentTokenStatus(tenantId, ticket.tokenId, controller.signal)
        if (controller.signal.aborted) return
        if (status.state === 'Active') await revokeEnrollmentToken(tenantId, ticket.tokenId, controller.signal)
        if (controller.signal.aborted) return
      }
      setTicket(null)
      const result = await createEnrollmentToken(tenantId, controller.signal)
      if (controller.signal.aborted) return
      setSecret(result.token)
      setTicket({ tokenId: result.tokenId, expiresAt: result.expiresAt })
      void client.invalidateQueries({ queryKey: agentQueryKeys.tokens(tenantId) })
      void client.invalidateQueries({ queryKey: ['tenant', tenantId, 'dashboard'] })
      onCreated?.()
    } catch (cause) { if (!controller.signal.aborted) setError(describeError(cause)) }
    finally { if (!controller.signal.aborted) setPending(false) }
  }
  const view = monitor.phase === 'Enrolled' || monitor.phase === 'Connecting' || monitor.phase === 'Online' ? 'connect' : step
  const packageReady = Boolean(distribution?.packages[platform === 'Windows' ? 'win-x64' : 'linux-x64'])
  const command = packageReady ? enrollmentCommands(platform, server, secret, name, language) : ''
  return <Dialog.Root open onOpenChange={(open) => { if (!open) close() }}>
    <Dialog.Portal><Dialog.Backdrop className="fixed inset-0 z-40 bg-scrim" />
      <DialogPopup size="xl" initialFocus={nameRef}>
        <DialogHeader title={tx("Yedekleme bilgisayarı ekle")} description={tx("Yedekleri alacak bilgisayara küçük bir program kurulur.")} />
        <DialogBody>
        <Stepper steps={[tx('Bilgisayar'), tx('Kurulum'), tx('Bağlantı')]} current={view === 'computer' ? 0 : view === 'install' ? 1 : 2} />
        {view === 'computer' && <form id="add-agent" className="space-y-4" onSubmit={(event) => { event.preventDefault(); if (name.trim() && server && packageReady) setStep('install') }}>
          <section className="space-y-4">
            <h2 className="font-medium text-foreground">{tx("Hangi bilgisayara kurulacak?")}</h2>
            <p className="text-sm text-muted-foreground"><span className="font-medium text-foreground">{tx("Neden soruluyor?")}</span>{' '}{tx("Ad, bilgisayarı listede tanımanızı sağlar; işletim sistemi doğru kurulum komutunu seçmemize yarar.")}</p>
            <div className="grid gap-4 sm:grid-cols-2">
              <Field label={tx("Bilgisayarın adı")} hint={tx("Tek komutla kurulum için ad gereklidir.")} required>{(control) => <TextInput {...control} ref={nameRef} required disabled={pending} value={name} maxLength={200} onChange={event => setName(event.target.value)} />}</Field>
              <Field label={tx("İşletim sistemi")}>{(control) => <Select {...control} disabled={pending} value={platform} onChange={event => setPlatform(event.target.value as AgentPlatform)}><option>Windows</option><option>Linux</option></Select>}</Field>
            </div>
          </section>
          {distribution && !server && <ErrorNotice what={tx("Sunucu HTTPS adresi ayarlanmamış.")} action={tx("Platform yöneticinizden sunucu HTTPS adresini ayarlamasını isteyin.")} />}
          {distribution && server && !packageReady && <ErrorNotice what={tx("Bu işletim sistemi için kurulum paketi yayımlanmamış.")} action={tx("Platform yöneticinizden kurulum paketini yayımlamasını isteyin.")} />}
          {distributionError && <ErrorNotice {...distributionError} />}
        </form>}
        {view === 'install' && <section className="space-y-3">
          <h2 className="font-medium text-foreground">{tx("Kurulum komutunu bilgisayarda çalıştırın")}</h2>
          <Card tone="subtle" className="space-y-2 text-sm text-muted-foreground">
            <p>{tx('Komut programı kurar, bilgisayarı kaydeder ve bağlar; soru sormaz. Kayıt anahtarını içerir.')}</p>
            {!distribution && !distributionError && <p>{tx('Kurulum dosyalarının hazır olup olmadığı denetleniyor…')}</p>}
            {distributionError && <ErrorNotice {...distributionError} />}
            {distribution && !packageReady && <ErrorNotice what={tx("Bu işletim sistemi için kurulum paketi yayımlanmamış.")} action={tx("Platform yöneticinizden kurulum paketini yayımlamasını isteyin.")} />}
          </Card>
          {!ticket && <p className="text-sm text-muted-foreground">{tx("Anahtarı oluşturduğunuzda komut burada görünür.")}</p>}
          {ticket && <div className="space-y-3">
            <EnrollmentInstructions phase={monitor.phase} paused={false} onRetry={monitor.retry} platform={platform} server={server} distribution={distribution ?? undefined} secret={secret} command={command} expiresAt={ticket.expiresAt} />
          </div>}
        </section>}
        {view === 'connect' && <section className="space-y-3">
          <h2 className="font-medium text-foreground">{tx("Bağlantı")}</h2>
          <EnrollmentPhaseStatus phase={monitor.phase} className="rounded-lg border border-border bg-card px-3 py-2 font-medium text-foreground" />
          {monitor.phase !== 'Online' && <p className="text-sm text-muted-foreground">{tx("Kimlik kaydedildi. Yedekleme programının çalıştığını ve sunucuya erişebildiğini kontrol edin; bağlantı bekleniyor.")}</p>}
          {monitor.agent && <>
            <Facts columns={1}><Fact label={tx("Ad")}>{monitor.agent.hostName ?? tx('Bildirilmedi')}</Fact></Facts>
            <TechnicalDetails items={[
              { label: tx('Bilgisayar kimliği'), value: monitor.agent.agentId },
              { label: tx('İşletim sistemi'), value: monitor.agent.osDescription ?? monitor.agent.platform },
              ...(monitor.agent.agentVersion ? [{ label: tx('Yedekleme programı sürümü'), value: monitor.agent.agentVersion }] : []),
            ]} />
          </>}
        </section>}
        {(error || monitor.error) && <ErrorNotice {...(error ?? monitor.error!)} />}
      </DialogBody>
      <DialogFooter>
        <WizardFooter className="w-full"
          back={view === 'install' && <Button variant="outline" disabled={pending} onClick={() => setStep('computer')}>{tx("Geri")}</Button>}
          cancel={<Dialog.Close render={<Button variant={monitor.phase === 'Online' ? 'default' : 'ghost'} />}>{monitor.phase === 'Online' ? tx('Tamam') : tx('Kapat')}</Dialog.Close>}>
          {monitor.paused && <Button variant="outline" onClick={monitor.retry}>{tx("Takibi tekrar dene")}</Button>}
          {view === 'computer' && <Button type="submit" form="add-agent" disabled={!server || !packageReady || !name.trim()}>{tx("İleri")}</Button>}
          {view === 'install' && <Button disabled={pending || !server || !packageReady || !name.trim()} onClick={() => void create()}>{pending ? tx('Oluşturuluyor…') : ticket ? tx('Yeni kayıt anahtarı oluştur') : tx('Kayıt anahtarı oluştur')}</Button>}
        </WizardFooter>
      </DialogFooter>
    </DialogPopup>
  </Dialog.Portal>
  </Dialog.Root>
}
