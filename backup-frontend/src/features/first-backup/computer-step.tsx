import { Section } from '@/components/ui/section'
import { tx, useLanguage } from '@/lib/i18n'
import { useEffect, useRef, useState } from 'react'
import { useQueryClient } from '@tanstack/react-query'
import { Button } from '@/components/ui/button'
import { Field } from '@/components/ui/field'
import { ErrorNotice } from '@/components/ui/notice'
import { Select, TextInput } from '@/components/ui/text-input'
import { createEnrollmentToken } from '@/features/agents/api'
import { enrollmentCommands, httpsServerOrigin, likelyPlatform, type AgentPlatform } from '@/features/agents/enrollment-commands'
import { agentQueryKeys, useAgentDistribution } from '@/features/agents/hooks'
import { useEnrollmentMonitor } from '@/features/agents/use-enrollment-monitor'
import { EnrollmentInstructions } from '@/features/agents/enrollment-instructions'
import { type ErrorDescription, describeError } from '@/lib/api/failure-messages'

const SLOW_AFTER_MS = 120_000

export function ComputerStep({ tenantId, onOnline }: { tenantId: string; onOnline: () => void | Promise<void> }) {
  const { language } = useLanguage()
  const client = useQueryClient()
  const distribution = useAgentDistribution()
  const [platform, setPlatform] = useState<AgentPlatform>(likelyPlatform)
  const [name, setName] = useState('')
  const [ticket, setTicket] = useState<{ tokenId: string; expiresAt: string } | null>(null)
  const [secret, setSecret] = useState('')
  const [pending, setPending] = useState(false)
  const [failure, setFailure] = useState<ErrorDescription | null>(null)
  const [slow, setSlow] = useState(false)
  const request = useRef<AbortController | null>(null)
  const monitor = useEnrollmentMonitor(tenantId, ticket, () => setSecret(''))
  const advance = useRef(onOnline)
  useEffect(() => { advance.current = onOnline })
  useEffect(() => () => { request.current?.abort() }, [])
  useEffect(() => { if (monitor.phase === 'Online') void advance.current() }, [monitor.phase])
  useEffect(() => {
    if (!ticket) return
    const timer = window.setTimeout(() => setSlow(true), SLOW_AFTER_MS)
    return () => { window.clearTimeout(timer); setSlow(false) }
  }, [ticket])

  const server = httpsServerOrigin(distribution.data?.serverUrl ?? '')
  const packageKey = platform === 'Windows' ? 'win-x64' : 'linux-x64'
  const packageReady = Boolean(distribution.data?.packages[packageKey])
  const ready = Boolean(server && packageReady)
  const command = ready ? enrollmentCommands(platform, server, secret, name, language) : ''

  async function create() {
    if (pending || !ready || !name.trim()) return
    const controller = new AbortController()
    request.current = controller
    setPending(true); setFailure(null)
    try {
      const result = await createEnrollmentToken(tenantId, controller.signal)
      if (controller.signal.aborted) return
      setSecret(result.token)
      setTicket({ tokenId: result.tokenId, expiresAt: result.expiresAt })
      void client.invalidateQueries({ queryKey: agentQueryKeys.tokens(tenantId) })
      void client.invalidateQueries({ queryKey: ['tenant', tenantId, 'dashboard'] })
    } catch (cause) { if (!controller.signal.aborted) setFailure(describeError(cause)) }
    finally { if (!controller.signal.aborted) setPending(false) }
  }

  return <Section title={tx('Yedekleme bilgisayarı ekle')} description={tx('Yedekleri alacak bilgisayara küçük bir program kurulur.')}><div className="space-y-4">
    <div className="grid gap-4 sm:grid-cols-2">
      <Field label={tx('Bilgisayarın adı')} hint={tx('Listede bilgisayarı bu adla tanırsınız.')} required>{control => <TextInput {...control} required autoFocus value={name} maxLength={200} onChange={event => setName(event.target.value)} />}</Field>
      <Field label={tx('İşletim sistemi')}>{control => <Select {...control} value={platform} onChange={event => setPlatform(event.target.value as AgentPlatform)}><option>Windows</option><option>Linux</option></Select>}</Field>
    </div>
    {distribution.isPending && <p className="text-sm text-muted-foreground">{tx('Kurulum dosyalarının hazır olup olmadığı denetleniyor…')}</p>}
    {distribution.error && <ErrorNotice error={distribution.error} onRetry={() => void distribution.refetch()} />}
    {distribution.data && !server && <ErrorNotice what={tx('Sunucu HTTPS adresi ayarlanmamış.')} action={tx('Platform yöneticinizden sunucu HTTPS adresini ayarlamasını isteyin.')} />}
    {distribution.data && server && !packageReady && <ErrorNotice what={tx('Bu işletim sistemi için kurulum paketi yayımlanmamış.')} action={tx('Platform yöneticinizden kurulum paketini yayımlamasını isteyin.')} />}
    {!ticket && <div><Button type="button" disabled={pending || !ready || !name.trim()} onClick={() => void create()}>{pending ? tx('Oluşturuluyor…') : tx('Kurulum komutunu oluştur')}</Button></div>}
    {failure && <ErrorNotice {...failure} onRetry={() => void create()} />}
    {ticket && <div className="space-y-3">
      <EnrollmentInstructions phase={monitor.phase} error={monitor.error} slow={slow} onNewCommand={() => void create()} newCommandDisabled={pending} platform={platform} server={server} distribution={distribution.data} secret={secret} command={command} expiresAt={ticket.expiresAt} />
      {monitor.paused && <Button type="button" variant="outline" onClick={monitor.retry}>{tx('Takibi tekrar dene')}</Button>}
    </div>}
  </div></Section>
}
