import { tx, useLanguage } from '@/lib/i18n'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { useState } from 'react'
import { StatusBadge } from '@/components/ui/status-badge'
import { Button } from '@/components/ui/button'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { EmptyState } from '@/components/ui/empty-state'
import { Notice } from '@/components/ui/notice'
import { Fact, Facts, Section } from '@/components/ui/section'
import { TechnicalDetails } from '@/components/ui/technical-details'
import { formatDateTime } from '@/lib/format'
import { AssignPlanDialog } from './assign-plan-dialog'
import { useRemoveSubscription, useResumeSubscription, useSuspendSubscription, useTenantSubscription } from './hooks'
import { OverrideDialog } from './override-dialog'
import { formatExactBytes } from './storage'
import { subscriptionActions, type SubscriptionAction } from './subscription-actions'
import { SubscriptionHistory } from './subscription-history'
import { assignedByLabel, overrideLabel, sourceLabel } from './subscription-labels'
import type { Subscription } from './types'
import { QueryState } from '@/components/data/query-state'
import { platformOnlyMessage } from '@/lib/api/failure-messages'
import { Disclosure } from '@/components/ui/disclosure'

const actionLabels: Record<SubscriptionAction, () => string> = {
  assign: () => tx('Plan ata'),
  change: () => tx('Planı değiştir'),
  suspend: () => tx('Askıya al'),
  resume: () => tx('Yeniden etkinleştir'),
  override: () => tx('Özel limit'),
  remove: () => tx('Planı kaldır'),
}

function Current({ subscription }: { subscription: Subscription }) {
  useLanguage()
  const effective = subscription.effectiveStorageLimit
  const unknown = tx('Henüz bildirilmedi')
  return <div className="space-y-4">
    <Facts columns={3}>
      <Fact label={tx("Plan")}><span className="font-medium">{subscription.planName}</span></Fact>
      <Fact label={tx("Durum")}><StatusBadge domain="subscription" status={subscription.status} /></Fact>
      <Fact label={tx("Limit kaynağı")}>{sourceLabel(effective.source)}</Fact>
    </Facts>
    {subscription.status === 'Expired' && <Notice tone="warning">{tx("Abonelik süresi doldu. Yeni bir plan atayabilirsiniz.")}</Notice>}
    <TechnicalDetails items={[
      ...(!effective.unlimited && effective.bytes !== null ? [{ label: tx("Etkin depolama limiti (bayt)"), value: formatExactBytes(effective.bytes) }] : []),
      ...(subscription.planStorageLimitBytes !== null ? [{ label: tx("Plan limiti (bayt)"), value: formatExactBytes(subscription.planStorageLimitBytes) }] : []),
      { label: tx("Override"), value: overrideLabel(subscription.storageLimitOverride) },
      { label: tx("Başlangıç"), value: formatDateTime(subscription.startsAt, unknown) },
      { label: tx("Bitiş"), value: subscription.endsAt ? formatDateTime(subscription.endsAt, unknown) : tx('Süresiz') },
      { label: tx("Atayan"), value: assignedByLabel(subscription) },
      { label: tx("Abonelik kimliği"), value: subscription.subscriptionId },
    ]} />
  </div>
}

export function SubscriptionSection({ tenantId, tenantName, editable: allowed = true }: { tenantId: string; tenantName: string; editable?: boolean }) {
  useLanguage()
  const large = useLargeScreen()
  const editable = allowed && large
  const query = useTenantSubscription(tenantId)
  const suspend = useSuspendSubscription(tenantId)
  const resume = useResumeSubscription(tenantId)
  const remove = useRemoveSubscription(tenantId)
  const [dialog, setDialog] = useState<SubscriptionAction | null>(null)
  const subscription = query.data?.subscription ?? null
  const { primary, others } = subscriptionActions(subscription)
  const close = () => setDialog(null)
  function open(action: SubscriptionAction) {
    suspend.reset()
    resume.reset()
    remove.reset()
    setDialog(action)
  }
  const button = (action: SubscriptionAction, variant: 'default' | 'outline') => <Button key={action} variant={variant} onClick={() => open(action)}>{actionLabels[action]()}</Button>
  return <div className="space-y-6">
    <Section card title={tx("Plan ve kota")} description={tx("Çalışma alanının planı, aboneliği ve geçerli depolama limiti.")}
      actions={editable && subscription && button(primary, 'default')}>
      <QueryState forbiddenMessage={platformOnlyMessage} isPending={query.isPending} error={query.error}>
        {query.data && (subscription
          ? <div className="space-y-4">
            <Current subscription={subscription} />
            {editable && others.length > 0 && <Disclosure title={tx("Diğer işlemler")}><div className="flex flex-wrap gap-2">{others.map((action) => button(action, 'outline'))}</div></Disclosure>}
          </div>
          : <EmptyState message={tx("Bu çalışma alanı için henüz bir plan atanmadı.")} action={editable ? button('assign', 'default') : undefined} />)}
      </QueryState>
    </Section>
    {subscription && <SubscriptionHistory tenantId={tenantId} />}
    {dialog === 'assign' && <AssignPlanDialog tenantId={tenantId} replacing={null} onClose={close} />}
    {dialog === 'change' && subscription && <AssignPlanDialog tenantId={tenantId} replacing={subscription} onClose={close} />}
    {dialog === 'override' && subscription && <OverrideDialog tenantId={tenantId} tenantName={tenantName} subscription={subscription} onClose={close} />}
    <ConfirmDialog destructive={false} open={dialog === 'suspend'} onClose={close} title={tx("Abonelik askıya alınsın mı?")} confirmLabel={tx("Askıya al")}
      consequence={{
        what: tx("“{0}” çalışma alanının aboneliği askıya alınır ve depolama limiti hemen değişir.", { "0": tenantName }),
        who: tx("Bu çalışma alanının tüm kullanıcıları ve yedekleme işleri etkilenir."),
        reversible: tx("Evet. Aboneliği yeniden etkinleştirebilirsiniz."),
      }}
      pending={suspend.isPending} error={suspend.error}
      onConfirm={() => suspend.mutate(undefined, { onSuccess: close })} />
    <ConfirmDialog destructive={false} open={dialog === 'resume'} onClose={close} title={tx("Abonelik yeniden etkinleştirilsin mi?")} confirmLabel={tx("Yeniden etkinleştir")}
      consequence={{
        what: tx("“{0}” çalışma alanının askıdaki aboneliği yeniden etkin olur ve depolama limiti hemen geri gelir.", { "0": tenantName }),
        who: tx("Bu çalışma alanının tüm kullanıcıları ve yedekleme işleri etkilenir."),
        reversible: tx("Evet. Aboneliği yeniden askıya alabilirsiniz."),
      }}
      pending={resume.isPending} error={resume.error}
      onConfirm={() => resume.mutate(undefined, { onSuccess: close })} />
    <ConfirmDialog destructive open={dialog === 'remove'} onClose={close} title={tx("Plan kaldırılsın mı?")} confirmLabel={tx("Planı kaldır")}
      consequence={{
        what: tx("“{0}” çalışma alanının planı kaldırılır, yeni yedekler hemen durur ve yedek silme geri sayımı başlar.", { "0": tenantName }),
        who: tx("Bu çalışma alanının tüm kullanıcıları ve yedekleme işleri etkilenir."),
        reversible: tx("Kısmen. Yeni bir plan atandığında bekleyen silmeler geri alınır; başlamış silmeler geri alınamaz."),
      }}
      pending={remove.isPending} error={remove.error}
      onConfirm={() => remove.mutate(undefined, { onSuccess: close })} />
  </div>
}
