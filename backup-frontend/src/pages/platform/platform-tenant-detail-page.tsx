import { tx, useLanguage } from '@/lib/i18n'
import { useEffect, useRef, useState, type FormEvent } from 'react'
import { Link, useParams } from 'react-router-dom'
import { CalendarClock, Monitor, Users } from 'lucide-react'
import { KpiCard } from '@/components/data/kpi-card'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import { DiscardDialog, UnsavedChangesGuard } from '@/features/backup-jobs/discard-changes-link'
import { focusOnMount } from '@/lib/focus-on-mount'
import { buttonVariants } from '@/components/ui/button-variants'
import { Field } from '@/components/ui/field'
import { DesktopNotice, Notice } from '@/components/ui/notice'
import { PageHeader } from '@/components/ui/page-header'
import { Section, SettingRow, SettingRows } from '@/components/ui/section'
import { Tabs } from '@/components/ui/tabs'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { AgentBreakdown } from '@/features/platform/agent-breakdown'
import { AuditTable } from '@/features/platform/audit-table'
import { platformCrumb } from '@/features/platform/crumbs'
import { usePlatformAudit, usePlatformTenant, useRenameTenant, useSetTenantEnrollment, useTenantDeletion } from '@/features/platform/hooks'
import { platformPaths } from '@/features/platform/paths'
import { TenantStorageSection } from '@/features/platform/storage/tenant-storage-section'
import { SubscriptionSection } from '@/features/platform/plans/subscription-section'
import { linkClass } from '@/components/ui/form-styles'
import { TextInput } from '@/components/ui/text-input'
import { MembershipsSection } from '@/features/platform/tenant-members'
import { TenantDeletionPanel, TenantDeletionRequest, TenantDeletionSummaryLine } from '@/features/platform/tenant-deletion'
import type { PlatformTenantDetail, TenantDeletionStatus } from '@/features/platform/types'
import { useUrlParams } from '@/features/lists/url-params'
import { PlatformTenantConnections } from '@/features/storage-connections/platform-tenant-connections'
import { ApiError } from '@/lib/api/client'
import { errorMessage, platformOnlyMessage } from '@/lib/api/failure-messages'
import { TenantSecurity } from '@/features/artifact-encryption/tenant-security'
import { formatDateTime } from '@/lib/format'
import { StatusBadge } from '@/components/ui/status-badge'
import { actionName } from '@/lib/accessible-name'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { TechnicalDetails } from '@/components/ui/technical-details'
import { QueryState } from '@/components/data/query-state'

const tabs = [
  { value: 'summary', get label() { return tx("Özet") } },
  { value: 'people', get label() { return tx("Kişiler") } },
  { value: 'subscription', get label() { return tx("Abonelik") } },
  { value: 'storage', get label() { return tx("Depolama") } },
  { value: 'storageConnections', get label() { return tx("Depolama bağlantıları") } },
  { value: 'computers', get label() { return tx("Yedekleme bilgisayarları") } },
  { value: 'security', get label() { return tx("Güvenlik") } },
] as const
const deletionTab = { value: 'deletion', get label() { return tx("Silme durumu") } } as const
type TabValue = (typeof tabs)[number]['value'] | typeof deletionTab.value

function hasRequestedAt(status: TenantDeletionStatus): status is TenantDeletionStatus & { requestedAt: string } {
  return status.requestedAt !== null
}

function RenameForm({ tenantId, name, onClose }: { tenantId: string; name: string; onClose: (saved: boolean) => void }) {
  useLanguage()
  const [draft, setDraft] = useState(name)
  const [discarding, setDiscarding] = useState(false)
  const large = useLargeScreen()
  const rename = useRenameTenant(tenantId)
  const invalid = rename.error instanceof ApiError && rename.error.field === 'name'
  const dirty = draft.trim() !== name
  function submit(event: FormEvent) {
    event.preventDefault()
    if (!large) return
    rename.mutate(draft.trim(), { onSuccess: () => onClose(true) })
  }
  return <Section headingRef={focusOnMount} title={tx("Çalışma alanı adı")} description={tx("Ad tüm listelerde ve audit kayıtlarında görünür.")}>
    <form onSubmit={submit} className="space-y-4">
      <div className="max-w-xl"><Field label={tx("Ad")} required>{(control) => <TextInput {...control} value={draft} maxLength={200} required aria-invalid={invalid} onChange={(event) => setDraft(event.target.value)} />}</Field></div>
      {rename.error && <p role="alert" className="text-sm text-error">{errorMessage(rename.error)}</p>}
      {!large && <DesktopNotice />}
      <div className="flex gap-2">
        <Button type="submit" disabled={!large || rename.isPending || !draft.trim() || draft.trim() === name}>{rename.isPending ? tx('Kaydediliyor…') : tx('Kaydet')}</Button>
        <Button type="button" variant="outline" disabled={rename.isPending} onClick={() => dirty ? setDiscarding(true) : onClose(false)}>{tx('Vazgeç')}</Button>
      </div>
    </form>
    <UnsavedChangesGuard dirty={dirty} />
    <DiscardDialog open={discarding} title={tx('Değişiklikler kaydedilmedi')} onClose={() => setDiscarding(false)} onDiscard={() => onClose(false)} />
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
  return <Section flush title={tx("Son audit kayıtları")} actions={<Link className={`${linkClass} text-sm`} to={platformPaths.audit(tenantId)}>{tx("Tüm audit kayıtları")}</Link>}>
    <QueryState forbiddenMessage={platformOnlyMessage} isPending={query.isPending} error={query.error}>
      {query.data && <AuditTable exception="activity-feed" rows={query.data.items} showTenant={false} emptyMessage={tx("Bu tenant için audit kaydı yok.")} />}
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

function TenantTabs({ tenant }: { tenant: PlatformTenantDetail }) {
  useLanguage()
  const large = useLargeScreen()
  const { get, update } = useUrlParams()
  const requested = get('tab')
  const deletion = useTenantDeletion(tenant.tenantId)
  const deletionStatus = deletion.data
  const deleting = deletionStatus && hasRequestedAt(deletionStatus) ? deletionStatus : null
  const items = deleting ? [deletionTab, ...tabs] : tabs
  const tab: TabValue = items.find((item) => item.value === requested)?.value ?? items[0].value
  const [renaming, setRenaming] = useState(false)
  const [renamed, setRenamed] = useState(false)
  const renameButton = useRef<HTMLButtonElement>(null)
  const restoreFocus = useRef(false)
  useEffect(() => {
    if (!renaming && restoreFocus.current) renameButton.current?.focus()
    restoreFocus.current = renaming
  }, [renaming])
  if (tab !== 'summary' && (renaming || renamed)) {
    setRenaming(false)
    setRenamed(false)
  }
  const closeRename = (saved: boolean) => { setRenamed(saved); setRenaming(false) }
  return <div className="space-y-6">
    <Tabs label={tx("Tenant bölümleri")} idPrefix="tenant" value={tab} items={items} onChange={(value) => update({ tab: value })} />
    <div role="tabpanel" id={`tenant-panel-${tab}`} aria-labelledby={`tenant-tab-${tab}`} className="space-y-6">
      {tab === 'deletion' && deleting && <TenantDeletionPanel tenantId={tenant.tenantId} tenantName={tenant.name} status={deleting} editable={large} />}
      {tab === 'summary' && (renaming
        ? <RenameForm tenantId={tenant.tenantId} name={tenant.name} onClose={closeRename} />
        : <>
          {deleting && <TenantDeletionSummaryLine tenantId={tenant.tenantId} />}
          <Card padding="none" className="grid divide-y divide-border sm:grid-cols-3 sm:divide-x sm:divide-y-0">
            <KpiCard bare icon={Users} to={`${platformPaths.tenant(tenant.tenantId)}?tab=people`} label={tx("Kişiler")} value={tenant.memberCount} />
            <KpiCard bare icon={Monitor} to={platformPaths.agents(tenant.tenantId)} label={tx("Yedekleme bilgisayarları")} value={tenant.agents.total} />
            <KpiCard bare icon={CalendarClock} to={`/tenants/${encodeURIComponent(tenant.tenantId)}/backup-jobs`} label={tx("Etkin yedekleme işleri")} value={tenant.enabledBackupJobs} />
          </Card>
          {renamed && <Notice tone="success">{tx("Tenant adı güncellendi.")}</Notice>}
          {large && <Section ><SettingRows>
            <SettingRow name={tx("Çalışma alanı adı")} value={tenant.name} action={<Button ref={renameButton} variant="outline" size="sm" aria-label={actionName(tx("Değiştir"), tx("Çalışma alanı adı"))} onClick={() => { setRenamed(false); setRenaming(true) }}>{tx("Değiştir")}</Button>} />
          </SettingRows></Section>}
          <RecentAudit tenantId={tenant.tenantId} />
          {large && deletionStatus && deletionStatus.requestedAt === null && <TenantDeletionRequest tenantId={tenant.tenantId} tenantName={tenant.name} />}
          <TechnicalDetails items={[{ label: tx('Tenant kimliği'), value: tenant.tenantId }]} />
        </>)}
      {tab === 'people' && <MembershipsSection tenantId={tenant.tenantId} tenantName={tenant.name} />}
      {tab === 'subscription' && <SubscriptionSection tenantId={tenant.tenantId} tenantName={tenant.name} editable={large} />}
      {tab === 'storage' && <TenantStorageSection tenantId={tenant.tenantId} tenantName={tenant.name} editable={large} />}
      {tab === 'storageConnections' && <PlatformTenantConnections tenantId={tenant.tenantId} tenantName={tenant.name} editable={large} />}
      {tab === 'computers' && <>
        <Section title={tx("Yedekleme bilgisayarlarının durumu")}><AgentBreakdown counts={tenant.agents} /></Section>
        <EnrollmentSection tenant={tenant} editable={large} />
        <TechnicalDetails items={[{ label: tx('Kayıt ayarı son değişiklik'), value: formatDateTime(tenant.enrollment.changedAt) }]} />
      </>}
      {tab === 'security' && <TenantSecurity tenantId={tenant.tenantId} tenantName={tenant.name} editable={large} />}
    </div>
  </div>
}

export function PlatformTenantDetailPage() {
  useLanguage()
  const { tenantId = '' } = useParams()
  const query = usePlatformTenant(tenantId)
  const deletion = useTenantDeletion(tenantId)
  const deletionPending = deletion.isPending
  const tenant = deletionPending ? undefined : query.data
  return <div className="space-y-6">
    {!tenant && <PageHeader crumbs={[platformCrumb, { label: tx('Çalışma alanları'), to: platformPaths.tenants }, { label: tx('Çalışma alanı') }]} title={tx("Çalışma alanı")} />}
    <QueryState forbiddenMessage={platformOnlyMessage} isPending={query.isPending || deletionPending} error={query.error} notFound={{ backTo: platformPaths.tenants, backLabel: tx('Çalışma alanları') }}>
      {tenant && <>
        <Header tenant={tenant} />
        <TenantTabs key={tenant.tenantId} tenant={tenant} />
      </>}
    </QueryState>
  </div>
}
