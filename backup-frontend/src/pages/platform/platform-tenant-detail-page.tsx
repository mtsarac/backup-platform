import { tx, useLanguage } from '@/lib/i18n'
import { useState, type FormEvent } from 'react'
import { Link, useParams } from 'react-router-dom'
import { CalendarClock, Monitor, Users } from 'lucide-react'
import { KpiCard } from '@/components/data/kpi-card'
import { Button } from '@/components/ui/button'
import { buttonVariants } from '@/components/ui/button-variants'
import { Field } from '@/components/ui/field'
import { Notice } from '@/components/ui/notice'
import { PageHeader } from '@/components/ui/page-header'
import { Section } from '@/components/ui/section'
import { Tabs } from '@/components/ui/tabs'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { AgentBreakdown } from '@/features/platform/agent-breakdown'
import { AuditTable } from '@/features/platform/audit-table'
import { platformCrumb } from '@/features/platform/crumbs'
import { usePlatformAudit, usePlatformTenant, useRenameTenant, useSetTenantEnrollment, useTenantDeletion } from '@/features/platform/hooks'
import { bareListClass } from '@/features/lists/list-empty'
import { platformPaths } from '@/features/platform/paths'
import { TenantStorageSection } from '@/features/platform/storage/tenant-storage-section'
import { SubscriptionSection } from '@/features/platform/plans/subscription-section'
import { linkClass } from '@/components/ui/form-styles'
import { TextInput } from '@/components/ui/text-input'
import { MembershipsSection } from '@/features/platform/tenant-members'
import { TenantDeletionPanel, TenantDeletionRequest, TenantDeletionSummaryLine } from '@/features/platform/tenant-deletion'
import type { PlatformTenantDetail } from '@/features/platform/types'
import { useUrlParams } from '@/features/lists/url-params'
import { PlatformTenantConnections } from '@/features/storage-connections/platform-tenant-connections'
import { ApiError } from '@/lib/api/client'
import { errorMessage, platformOnlyMessage } from '@/lib/api/failure-messages'
import { WrapKeysSection } from '@/features/artifact-encryption/wrap-keys-section'
import { formatDateTime } from '@/lib/format'
import { StatusBadge } from '@/components/ui/status-badge'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { TechnicalDetails } from '@/components/ui/technical-details'
import { useTenantEncryption } from '@/features/artifact-encryption/hooks'
import { TenantKeysSection } from '@/features/artifact-encryption/tenant-recovery-key-section'
import { QueryState } from '@/components/data/query-state'

const tabs = [
  { value: 'summary', get label() { return tx("Özet") } },
  { value: 'people', get label() { return tx("Kişiler") } },
  { value: 'subscription', get label() { return tx("Abonelik") } },
  { value: 'storage', get label() { return tx("Depolama") } },
  { value: 'computers', get label() { return tx("Yedekleme bilgisayarları") } },
  { value: 'security', get label() { return tx("Güvenlik") } },
] as const
const tenantMembershipMessage = () => tx('Tenant kurtarma anahtarını yalnızca bu çalışma alanının üyeleri görüntüleyebilir ve yönetebilir; platform yöneticisi yetkisi bunu kapsamaz.')
const deletionTab = { value: 'deletion', get label() { return tx("Silme") } } as const
type TabValue = (typeof tabs)[number]['value'] | typeof deletionTab.value

function RenameForm({ tenantId, name }: { tenantId: string; name: string }) {
  useLanguage()
  const [draft, setDraft] = useState(name)
  const [saved, setSaved] = useState(false)
  const rename = useRenameTenant(tenantId)
  const invalid = rename.error instanceof ApiError && rename.error.field === 'name'
  function submit(event: FormEvent) {
    event.preventDefault()
    setSaved(false)
    rename.mutate(draft.trim(), { onSuccess: () => setSaved(true) })
  }
  return <Section title={tx("Tenant adı")} description={tx("Ad tüm listelerde ve audit kayıtlarında görünür.")}>
    <form onSubmit={submit} className="space-y-3">
      <div className="flex flex-wrap items-end gap-3">
        <div className="min-w-0 flex-1 basis-64"><Field label={tx("Ad")} required>{(control) => <TextInput {...control}  value={draft} maxLength={200} required aria-invalid={invalid} onChange={(event) => { setSaved(false); setDraft(event.target.value) }} />}</Field></div>
        <Button type="submit" disabled={rename.isPending || !draft.trim() || draft.trim() === name}>{rename.isPending ? tx('Kaydediliyor…') : tx('Yeniden adlandır')}</Button>
      </div>
      {rename.error && <p role="alert" className="text-sm text-error">{errorMessage(rename.error)}</p>}
      {saved && <Notice tone="success">{tx("Tenant adı güncellendi.")}</Notice>}
    </form>
  </Section>
}

function EnrollmentSection({ tenant, editable }: { tenant: PlatformTenantDetail; editable: boolean }) {
  useLanguage()
  const [confirmOpen, setConfirmOpen] = useState(false)
  const change = useSetTenantEnrollment(tenant.tenantId)
  const enabled = tenant.enrollment.enabled
  return <>
    <Section title={tx("Yedekleme bilgisayarı kaydı")} description={tx("Kaydı kapatmak mevcut yedekleme bilgisayarlarını etkilemez; yalnızca yeni kayıtları engeller.")}
      actions={editable && <Button role="switch" aria-checked={enabled} aria-label={tx("Yeni yedekleme bilgisayarı kayıtlarına izin ver")} variant="outline" onClick={() => { change.reset(); setConfirmOpen(true) }}>{enabled ? tx('Kaydı kapat') : tx('Kaydı aç')}</Button>} />
    <ConfirmDialog destructive={false} open={confirmOpen} onClose={() => setConfirmOpen(false)} title={enabled ? tx('Bilgisayar kaydı kapatılsın mı?') : tx('Bilgisayar kaydı açılsın mı?')}
      consequence={{
        what: enabled ? tx("“{0}” çalışma alanında yeni yedekleme bilgisayarı kayıtları engellenir.", { "0": tenant.name }) : tx("“{0}” çalışma alanında yeni yedekleme bilgisayarı kayıtlarına izin verilir.", { "0": tenant.name }),
        who: tx("Mevcut yedekleme bilgisayarları etkilenmez; yalnızca yeni kayıtlar etkilenir."),
        reversible: tx("Evet. Kaydı istediğiniz zaman yeniden açabilir veya kapatabilirsiniz."),
      }}
      confirmLabel={enabled ? tx('Kaydı kapat') : tx('Kaydı aç')} pending={change.isPending} error={change.error}
      onConfirm={() => change.mutate(!enabled, { onSuccess: () => setConfirmOpen(false) })} />
  </>
}

function RecentAudit({ tenantId }: { tenantId: string }) {
  useLanguage()
  const query = usePlatformAudit({ tenantId, page: 1, pageSize: 3 })
  return <Section title={tx("Son audit kayıtları")} flush className="overflow-hidden" actions={<Link className={`${linkClass} text-sm`} to={platformPaths.audit(tenantId)}>{tx("Tüm audit kayıtları")}</Link>}>
    <QueryState forbiddenMessage={platformOnlyMessage} isPending={query.isPending} error={query.error}>
      {query.data && <AuditTable className={bareListClass} rows={query.data.items} showTenant={false} emptyMessage={tx("Bu tenant için audit kaydı yok.")} />}
    </QueryState>
  </Section>
}

function Header({ tenant }: { tenant: PlatformTenantDetail }) {
  useLanguage()
  return <PageHeader crumbs={[platformCrumb, { label: tx('Çalışma alanları'), to: platformPaths.tenants }, { label: tenant.name }]} title={tenant.name}
    meta={<>
      <StatusBadge variant={tenant.enrollment.enabled ? 'success' : 'neutral'}>{tenant.enrollment.enabled ? tx('Kayıt açık') : tx('Kayıt kapalı')}</StatusBadge>
    </>}
    actions={<div className="flex flex-wrap gap-2">
      <Link className={buttonVariants({ variant: 'outline' })} to={`/tenants/${encodeURIComponent(tenant.tenantId)}`}>{tx("Yönet")}</Link>
      <Link className={buttonVariants({ variant: 'outline' })} to={platformPaths.agents(tenant.tenantId)}>{tx("Yedekleme bilgisayarlarını görüntüle")}</Link>
    </div>} />
}

function RecoveryKeys({ tenant }: { tenant: PlatformTenantDetail }) {
  const encryption = useTenantEncryption(tenant.tenantId)
  return <QueryState forbiddenMessage={tenantMembershipMessage} isPending={encryption.isPending} error={encryption.error}>
    {encryption.data && <TenantKeysSection tenantId={tenant.tenantId} tenantName={tenant.name} encryption={encryption.data} platformView />}
  </QueryState>
}


function TenantTabs({ tenant }: { tenant: PlatformTenantDetail }) {
  useLanguage()
  const large = useLargeScreen()
  const { get, update } = useUrlParams()
  const requested = get('tab')
  const deletion = useTenantDeletion(tenant.tenantId)
  const deleting = large ? deletion.data : null
  const items = deleting ? [deletionTab, ...tabs] : tabs
  const tab: TabValue = items.find((item) => item.value === requested)?.value ?? items[0].value
  return <div className="space-y-6">
    <Tabs label={tx("Tenant bölümleri")} idPrefix="tenant" value={tab} items={items} onChange={(value) => update({ tab: value })} />
    <div role="tabpanel" id={`tenant-panel-${tab}`} aria-labelledby={`tenant-tab-${tab}`} className="space-y-6">
      {tab === 'deletion' && deleting && <TenantDeletionPanel tenantId={tenant.tenantId} tenantName={tenant.name} status={deleting} />}
      {tab === 'summary' && <>
        {deleting && <TenantDeletionSummaryLine tenantId={tenant.tenantId} />}
        <div className="grid items-start gap-4 sm:grid-cols-3"><KpiCard icon={Users} to={`${platformPaths.tenant(tenant.tenantId)}?tab=people`} label={tx("Kişiler")} value={tenant.memberCount} /><KpiCard icon={Monitor} to={platformPaths.agents(tenant.tenantId)} label={tx("Yedekleme bilgisayarları")} value={tenant.agents.total} /><KpiCard icon={CalendarClock} to={`/tenants/${encodeURIComponent(tenant.tenantId)}/backup-jobs`} label={tx("Etkin yedekleme işleri")} value={tenant.enabledBackupJobs} /></div>
        {large && <RenameForm key={tenant.name} tenantId={tenant.tenantId} name={tenant.name} />}
        <RecentAudit tenantId={tenant.tenantId} />
        {large && deletion.data === null && <TenantDeletionRequest tenantId={tenant.tenantId} tenantName={tenant.name} />}
        <TechnicalDetails items={[{ label: tx('Tenant kimliği'), value: tenant.tenantId }]} />
      </>}
      {tab === 'people' && <MembershipsSection tenantId={tenant.tenantId} tenantName={tenant.name} />}
      {tab === 'subscription' && <SubscriptionSection tenantId={tenant.tenantId} tenantName={tenant.name} editable={large} />}
      {tab === 'storage' && <>
        <TenantStorageSection tenantId={tenant.tenantId} tenantName={tenant.name} editable={large} />
        <PlatformTenantConnections tenantId={tenant.tenantId} tenantName={tenant.name} editable={large} />
      </>}
      {tab === 'computers' && <>
        <Section title={tx("Yedekleme bilgisayarlarının durumu")}><AgentBreakdown counts={tenant.agents} /></Section>
        <EnrollmentSection tenant={tenant} editable={large} />
        <TechnicalDetails items={[{ label: tx('Kayıt ayarı son değişiklik'), value: formatDateTime(tenant.enrollment.changedAt) }]} />
      </>}
      {tab === 'security' && <>
        <WrapKeysSection tenantId={tenant.tenantId} tenantName={tenant.name} editable={large} />
        <RecoveryKeys tenant={tenant} />
      </>}
    </div>
  </div>
}

export function PlatformTenantDetailPage() {
  useLanguage()
  const { tenantId = '' } = useParams()
  const query = usePlatformTenant(tenantId)
  const large = useLargeScreen()
  const deletion = useTenantDeletion(tenantId)
  const deletionPending = large && deletion.isPending
  const tenant = deletionPending ? undefined : query.data
  return <div className="space-y-6">
    {!tenant && <PageHeader crumbs={[platformCrumb, { label: tx('Çalışma alanları'), to: platformPaths.tenants }, { label: tx('Çalışma alanı') }]} title={tx("Çalışma alanı")} />}
    <QueryState forbiddenMessage={platformOnlyMessage} isPending={query.isPending || deletionPending} error={query.error} notFound={{ backTo: platformPaths.tenants, backLabel: tx('Çalışma alanları') }}>
      {tenant && <>
        <Header tenant={tenant} />
        <TenantTabs tenant={tenant} />
      </>}
    </QueryState>
  </div>
}
