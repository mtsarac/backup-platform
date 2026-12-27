import { useEffect, useRef, useState } from 'react'
import { tx, useLanguage } from '@/lib/i18n'
import { RadioField } from '@/components/ui/radio-field'
import { SearchablePicker } from '@/components/ui/searchable-picker'
import { FormGrid, Question } from '@/features/backup-jobs/job-form-fields'
import { CertificateTrustField } from '@/features/backup-jobs/certificate-trust-field'
import { fieldKit, type FieldErrors } from '@/features/backup-jobs/job-field-kit'
import type { BackupConfiguration } from '@/features/backup-jobs/types'
import { DatabaseLoginFields } from '@/features/backup-jobs/database-login-fields'
import { Button } from '@/components/ui/button'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { DiscoverySourcePicker } from '@/features/backup-jobs/discovery-source-picker'
import { engineLabels, instanceEndpoint } from '@/features/discovery/status'
import { FileTreePicker } from '@/features/file-browsing/file-tree-picker'
import { FILE_BROWSE_CAPABILITY } from '@/features/file-browsing/types'
import { defaultFiles, type Engine } from '@/features/backup-jobs/job-form-values'
import type { JobFormState } from '@/features/backup-jobs/use-job-form'
import { isFeatureEnabled } from '@/features/feature-flags/feature-flags'
import { errorMessage } from '@/lib/api/failure-messages'
import { statusLabel } from '@/lib/status'

interface GroupProps { configuration: BackupConfiguration; errors: FieldErrors; onChange: (configuration: BackupConfiguration) => void; agentId?: string; agentStatus?: string; browseSupported?: boolean; portDraft: string | undefined; onPortDraft: (draft?: string) => void }
const engines: readonly (readonly [Engine, string])[] = [['mssql', 'Microsoft SQL Server'], ['postgres', 'PostgreSQL']]

function EngineGroup({ engine, onEngine }: { engine: Engine; onEngine: (engine: Engine) => void }) {
  useLanguage()
  return <div role="group" aria-label={tx('Kaynak türü')} className="mb-4 flex flex-wrap gap-4">
    {engines.map(([value, label]) => <RadioField key={value} className="font-medium text-foreground" name="engine" value={value} checked={engine === value} onChange={() => onEngine(value)} label={label} />)}
  </div>
}

export function FileSourceGroup({ configuration, errors, onChange, agentId, agentStatus, browseSupported }: GroupProps) {
  useLanguage()
  const files = configuration.files ?? defaultFiles
  const snapshotsOn = isFeatureEnabled('windowsVss') || isFeatureEnabled('linuxSnapshots')
  const pathError = (field: string) => Object.entries(errors).find(([key]) => key === field || key.startsWith(`${field}[`) || key.startsWith(`${field}.`))?.[1]
  const hint = <p className="text-sm text-muted-foreground md:col-span-2">{tx('Klasör ve dosyaları işaretleyerek seçin; seçim bu bilgisayardan alınır. Dosya izinleri ve bütünlük bilgisi yedekte korunur. Yedekleme sırasında okunamayan veya değişen dosyalar atlanır ve nedenleriyle birlikte listelenir.')}{snapshotsOn && ' ' + tx('Noktasal görünüm için yapılandırılmış snapshot kaynağı kullanın.')}</p>
  if (!agentId || agentStatus !== 'Online') return <FormGrid><Notice tone="info" title={tx('Dosya taraması bu bilgisayarda kullanılamıyor')}>{tx('Bu yedekleme bilgisayarı çevrimdışı. Disk ve klasör seçmek için bilgisayarı çevrimiçi yapın.')}</Notice>{hint}</FormGrid>
  if (!browseSupported) return <FormGrid><Notice tone="info" title={tx('Dosya taraması bu bilgisayarda kullanılamıyor')}>{tx('Bu bilgisayardaki yedekleme programı klasör seçmek için çok eski. Programı güncelleyin.')}</Notice>{hint}</FormGrid>
  return <FormGrid>
    <FileTreePicker agentId={agentId} reference={configuration.database} error={pathError('configuration.database') ?? errors['configuration.database']}
      onReferenceChange={database => onChange({ ...configuration, database, files: { ...files, paths: [], excludes: [] } })}
      selectedPaths={files.paths}
      onSelectedChange={paths => onChange({ ...configuration, files: { ...files, paths } })}
      excludes={files.excludes}
      onExcludesChange={excludes => onChange({ ...configuration, files: { ...files, excludes } })} />
    {hint}
    {pathError('configuration.files.paths') ?? errors['configuration.files'] ? <p role="alert" className="text-sm text-error md:col-span-2">{pathError('configuration.files.paths') ?? errors['configuration.files']}</p> : null}
  </FormGrid>
}

export function DatabaseSourceGroup({ configuration, errors, onChange, portDraft, onPortDraft }: GroupProps) {
  useLanguage()
  const { text, check, port } = fieldKit(errors)
  const isPg = configuration.engine === 'postgres'
  return <FormGrid>
    {text('configuration.host', isPg ? tx('PostgreSQL host') : tx('SQL Server host / instance'), configuration.host, host => onChange({ ...configuration, host, trustServerCertificate: false }), false, true)}
    {port('configuration.port', tx('Port'), configuration.port, portDraft, port => onChange({ ...configuration, port, trustServerCertificate: false }), onPortDraft)}
    {text('configuration.database', 'Database', configuration.database, database => onChange({ ...configuration, database }), false, true)}
    {!isPg && <div role="group" aria-label={tx('Giriş yöntemi')} className="flex flex-wrap gap-4 md:col-span-2">
      <RadioField name="configuration-auth" checked={configuration.integratedSecurity} onChange={() => onChange({ ...configuration, integratedSecurity: true })} label={tx('Windows hesabıyla giriş yap')} />
      <RadioField name="configuration-auth" checked={!configuration.integratedSecurity} onChange={() => onChange({ ...configuration, integratedSecurity: false })} label={tx('SQL Server oturumu (kullanıcı adı ve parola)')} />
    </div>}
    {!(!isPg && configuration.integratedSecurity) && <DatabaseLoginFields idPrefix="configuration-login" login={configuration.databaseLogin} hasStored={Boolean(configuration.databaseCredentialReference)}
      errors={{ userName: errors['configuration.databaseLogin.userName'], password: errors['configuration.databaseLogin.password'] }}
      onChange={databaseLogin => onChange({ ...configuration, databaseLogin })} />}
    <div className="md:col-span-2">
      {check('Bağlantıyı şifrele', configuration.encrypt, encrypt => onChange({ ...configuration, encrypt, ...(!encrypt ? { trustServerCertificate: false } : {}) }))}
      {!configuration.encrypt && <p className="text-sm text-muted-foreground">{tx('Kapatırsanız parola ağda korunmadan gidebilir; yalnızca TLS desteklemeyen sunucular için kapatın.')}</p>}
      <CertificateTrustField checked={configuration.trustServerCertificate} encrypt={configuration.encrypt} onChange={trust => onChange({ ...configuration, trustServerCertificate: trust })} />
    </div>
    <p className="text-sm text-muted-foreground md:col-span-2">{isPg ? tx("Parola şifrelenerek saklanır ve bir daha gösterilmez. Bu iş yalnızca burada girilen kullanıcıyla bağlanır.") : tx("Parola şifrelenerek saklanır ve bir daha gösterilmez. Bu iş yalnızca burada girilen kullanıcıyla bağlanır; aynı makinedeki diğer SQL Server sürümlerinin ve kullanıcıların girişleri birbirine karışmaz.")}</p>
    {isPg && <p className="text-sm text-muted-foreground md:col-span-2">{tx("Full Backup, pg_dump custom-format mantıksal arşividir; WAL/PITR veya fiziksel küme yedeği değildir. Database adı en fazla 63 UTF-8 byte olabilir. PostgreSQL kullanıcı adı ve parolası gerekir.")}</p>}
  </FormGrid>
}

const sourceErrorKeys = ['source', 'configuration.host', 'configuration.database', 'configuration.port', 'configuration.databaseLogin.userName', 'configuration.databaseLogin.password']

function DiscoveredSource({ form }: { form: JobFormState }) {
  useLanguage()
  const { values, agents, discovered } = form
  if (!discovered) return null
  const computer = agents.isPending ? tx('Yükleniyor…') : agents.data?.find(item => item.agentId === discovered.agentId)?.hostName ?? tx('Adsız bilgisayar')
  const rows: readonly (readonly [string, string])[] = [
    [tx('Yedekleme bilgisayarı'), computer],
    [tx('Veritabanı sunucusu'), discovered.displayName + ' · ' + engineLabels[discovered.engine] + ' · ' + instanceEndpoint(discovered)],
    [tx('Veritabanı'), values.selected.join(', ')],
  ]
  return <div className="space-y-3">
    <div className="flex flex-wrap items-center justify-between gap-2">
      <h3 className="font-medium text-foreground">{tx("Seçilen kaynak")}</h3>
      <Button type="button" variant="outline" size="sm" onClick={form.clearDiscovery}>{tx("Değiştir")}</Button>
    </div>
    <dl className="grid gap-x-4 gap-y-1 text-sm sm:grid-cols-[max-content_1fr]">
      {rows.map(([term, detail]) => <div key={term} className="contents"><dt className="text-muted-foreground">{term}</dt><dd className="min-w-0 break-words text-foreground">{detail}</dd></div>)}
    </dl>
    {values.selected.length > 1 && <p className="text-sm text-muted-foreground">{tx("Her veritabanı için ayrı bir yedekleme işi oluşturulur.")}</p>}
  </div>
}

function DiscoverySourceChoice({ form }: { form: JobFormState }) {
  useLanguage()
  const { agents, values } = form
  const manual = () => form.set({ sourceMode: 'manual' })
  if (agents.isPending) return <p role="status" className="text-sm text-muted-foreground">{tx("Bilgisayar listesi yükleniyor…")}</p>
  if (agents.error) return <ErrorNotice title={tx("Bilgisayar listesi alınamadı")} error={agents.error} onRetry={() => void agents.refetch()} />
  return <div className="space-y-4">
    <div className="space-y-3">
      <div>
        <h3 className="font-medium text-foreground">{tx("Otomatik keşiften seç")} <span className="text-sm font-normal text-muted-foreground">{tx("(önerilen)")}</span></h3>
        <p className="text-sm text-muted-foreground">{tx("Veritabanı sunucusu ve veritabanı, bulunanlar arasından seçilir; bağlantı bilgileri kendiliğinden gelir.")}</p>
      </div>
      <DiscoverySourcePicker agents={(agents.data ?? []).filter(item => item.agentId === values.agentId)} agentId={values.agentId} instanceId={form.prefillInstanceId} onApply={form.applyDiscovery} onManual={manual} />
    </div>
  </div>
}

export function SourceStep({ form }: { form: JobFormState }) {
  useLanguage()
  const { values, errors, agents, set, setConfiguration, chooseAgent } = form
  const { configuration } = values
  const { text } = fieldKit(errors)
  const isFiles = configuration.engine === 'file-system'
  const manual = isFiles || values.sourceMode === 'manual'
  const picked = Boolean(form.discovered) && values.selected.length > 0
  const sourceError = sourceErrorKeys.map(key => errors[key]).find(Boolean)
  const group = { configuration, errors, onChange: setConfiguration, agentId: values.agentId, agentStatus: (agents.data ?? []).find(item => item.agentId === values.agentId)?.operationalStatus, portDraft: values.portDraft, onPortDraft: (draft?: string) => set({ portDraft: draft }), browseSupported: (agents.data ?? []).find(item => item.agentId === values.agentId)?.capabilities?.some(item => item.identifier === FILE_BROWSE_CAPABILITY && item.support === 'Supported') ?? false }
  const kindChosen = values.sourceKind !== null
  const sourceVisible = kindChosen && Boolean(values.agentId)
  const sourceTitle = isFiles ? tx('Hangi dosya ve klasörleri yedekleyeceğiz?') : tx('Hangi veritabanını yedekleyeceğiz?')
  const detailsHeading = useRef<HTMLHeadingElement>(null)
  const sourceHeading = useRef<HTMLHeadingElement>(null)
  const shown = useRef({ details: kindChosen, source: sourceVisible })
  const [announcement, setAnnouncement] = useState('')
  useEffect(() => {
    const next = { details: kindChosen, source: sourceVisible }
    if (next.source && !shown.current.source) { sourceHeading.current?.focus(); setAnnouncement(sourceTitle) }
    else if (next.details && !shown.current.details) { detailsHeading.current?.focus(); setAnnouncement(tx('Yedekleme işi ve bilgisayar')) }
    shown.current = next
  }, [kindChosen, sourceVisible, sourceTitle])
  useEffect(() => {
    if (!kindChosen || values.agentId) return
    const usable = (agents.data ?? []).filter(item => item.operationalStatus === 'Online')
    if (usable.length === 1) chooseAgent(usable[0]!.agentId)
  }, [kindChosen, values.agentId, agents.data, set, chooseAgent])
  return <>
    <p role="status" className="sr-only">{announcement}</p>
    <Question title={tx('Neyi yedekleyeceğiz?')} why={tx('Seçiminiz sonraki adımları belirler: veritabanı yedeği veya dosya ve klasör yedeği.')}>
      <div role="radiogroup" aria-label={tx('Yedek türü')} className="grid gap-3 sm:grid-cols-2">
        <RadioField name="backup-kind" value="database" checked={values.sourceKind === 'database'} onChange={() => form.chooseSourceKind('database')} className="items-start rounded-lg border border-border p-4 font-medium text-foreground" label={<span className="space-y-1"><span className="block">{tx('Veritabanı')}</span><span className="block text-sm font-normal text-muted-foreground">{tx('SQL Server veya PostgreSQL veritabanı')}</span></span>} />
        <RadioField name="backup-kind" value="files" checked={values.sourceKind === 'files'} onChange={() => form.chooseSourceKind('files')} className="items-start rounded-lg border border-border p-4 font-medium text-foreground" label={<span className="space-y-1"><span className="block">{tx('Dosya ve klasörler')}</span><span className="block text-sm font-normal text-muted-foreground">{tx('Bilgisayardaki klasör ve dosyaları ağaçtan seçin')}</span></span>} />
      </div>
      {errors.sourceKind && <p role="alert" className="mt-3 text-sm text-error">{errors.sourceKind}</p>}
    </Question>
    {kindChosen && <Question headingRef={detailsHeading} title={tx('Yedekleme işi ve bilgisayar')} why={tx('İşi listelerde bu adla tanırsınız; yedeği, kaynağa ulaşabilen yedekleme bilgisayarındaki program alır.')}>
      <FormGrid>
        {text('name', tx('İş adı'), values.name, name => set({ name }), false, true)}
        <div className="min-w-0 space-y-1">
          <SearchablePicker label={tx('Yedekleme bilgisayarı')} placeholder={tx('Yedekleme bilgisayarı seçin')} value={values.agentId} onChange={agentId => form.chooseAgent(agentId)} error={errors.agentId}
            options={[
              ...(values.agentId && !agents.data?.some(item => item.agentId === values.agentId) ? [{ value: values.agentId, label: tx('Adsız bilgisayar'), description: values.agentId }] : []),
              ...(agents.data ?? []).map(item => ({ value: item.agentId, label: item.hostName ?? tx('Adsız bilgisayar'), description: statusLabel('agent', item.operationalStatus) })),
            ]} />
          {agents.isPending && <p role="status" className="text-sm text-muted-foreground">{tx("Bilgisayar listesi yükleniyor…")}</p>}{agents.error && <p role="alert" className="text-sm text-error">{errorMessage(agents.error)}</p>}
        </div>
      </FormGrid>
    </Question>}
    {sourceVisible && <Question table={!manual && !picked} headingRef={sourceHeading} title={sourceTitle} why={tx('Yedeğin neyi kapsayacağını ve oraya nasıl ulaşılacağını bilmemiz gerekir.')}>
      {manual ? <>
        {!isFiles && <Button type="button" variant="ghost" size="sm" className="mb-4" onClick={() => set({ sourceMode: 'discovery' })}>{tx("Otomatik keşiften seç")}</Button>}
        {!isFiles && <EngineGroup engine={configuration.engine} onEngine={form.changeEngine} />}
        {isFiles ? <FileSourceGroup key={configuration.engine} {...group} /> : <DatabaseSourceGroup key={configuration.engine} {...group} />}
      </> : <>
        {picked ? <DiscoveredSource form={form} /> : <DiscoverySourceChoice form={form} />}
        {sourceError && <p role="alert" className="mt-3 text-sm text-error">{sourceError}</p>}
      </>}
    </Question>}
  </>
}
