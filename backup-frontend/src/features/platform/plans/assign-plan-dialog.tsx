import { formatNumber } from '@/lib/format'
import { tx, useLanguage } from '@/lib/i18n'
import { useState } from 'react'
import { Field } from '@/components/ui/field'
import { CheckField } from '@/components/ui/check-field'
import { DatePicker } from '@/components/ui/date-picker'
import { FormDialog } from '@/components/ui/form-dialog'
import { dayEndInstant } from '@/features/lists/day-range'
import { ErrorNotice } from '@/components/ui/notice'
import { SearchablePicker } from '@/components/ui/searchable-picker'
import { useAssignSubscriptionPlan, usePlans } from './hooks'
import { resolveOverride, type OverrideDraft } from './override-draft'
import { OverrideFields } from './override-fields'
import type { AssignSubscriptionInput, Plan, Subscription } from './types'

export function AssignPlanDialog({ tenantId, replacing, onClose }: { tenantId: string; replacing: Pick<Subscription, 'planId' | 'planName'> | null; onClose: () => void }) {
  useLanguage()
  const [search, setSearch] = useState('')
  const plans = usePlans({ enabled: 'true', ...(search ? { search } : {}), page: 1, pageSize: 100 })
  const [chosen, setChosen] = useState<Plan | null>(null)
  const [showSystem, setShowSystem] = useState(false)
  const [override, setOverride] = useState<OverrideDraft>({ kind: 'none', gb: '' })
  const [overrideError, setOverrideError] = useState('')
  const [endsAt, setEndsAt] = useState('')
  const assign = useAssignSubscriptionPlan(tenantId)
  const options = (plans.data?.items.filter((plan) => (showSystem || !plan.isSystem) && plan.planId !== replacing?.planId) ?? [])
    .toSorted((a, b) => (a.storageLimitBytes ?? Number.MAX_SAFE_INTEGER) - (b.storageLimitBytes ?? Number.MAX_SAFE_INTEGER) || a.name.localeCompare(b.name))
  function submit() {
    if (!chosen) return
    const input: AssignSubscriptionInput = { planId: chosen.planId }
    const resolved = resolveOverride(override)
    if ('error' in resolved) { setOverrideError(resolved.error); return }
    setOverrideError('')
    if (resolved.value.kind !== 'none') input.storageLimitOverride = resolved.value
    if (endsAt) input.endsAt = dayEndInstant(endsAt)
    assign.mutate(input, { onSuccess: onClose })
  }
  return <FormDialog title={replacing ? tx('Planı değiştir') : tx('Plan ata')} submitLabel={replacing ? tx('Planı değiştir') : tx('Plan ata')} pendingLabel={tx("Kaydediliyor…")}
    description={replacing ? tx("Mevcut abonelik “{0}” planından değiştirilir ve geçmişte “Değiştirildi” olarak kalır. Override yeni plana taşınmaz.", { "0": replacing.planName }) : tx('Bu çalışma alanı için yeni bir abonelik başlatılır.')}
    pending={assign.isPending} disabled={!chosen} error={assign.error} onSubmit={submit} onClose={onClose}>
    <SearchablePicker label={tx("Plan")} placeholder={tx("Plan seçin")} value={chosen?.planId ?? ''} selectedLabel={chosen?.name} onSearchChange={setSearch}
      onChange={(planId) => setChosen(options.find((plan) => plan.planId === planId) ?? null)}
      options={options.map((plan) => ({ value: plan.planId, label: plan.name, description: [plan.storageLimitBytes === null ? tx('Limitsiz') : `${formatNumber(Math.round(plan.storageLimitBytes / 10_000_000) / 100, 2)} GB`, tx('{0} çalışma alanı', { '0': plan.tenantCount }), ...(plan.isSystem ? [tx('Sistem planı')] : [])].join(' · ') }))} />
    {plans.error && <ErrorNotice title={tx("Planlar alınamadı")} error={plans.error} onRetry={() => void plans.refetch()} />}
    {plans.data && plans.data.totalCount > plans.data.items.length && <p className="text-sm text-muted-foreground">{tx("İlk {0} plan gösteriliyor; diğerleri için adı yazarak arayın.", { "0": plans.data.items.length })}</p>}
    <CheckField label={tx("Sistem planlarını göster")} checked={showSystem} onChange={(event) => { setShowSystem(event.target.checked); setChosen(null) }} />
    <OverrideFields draft={override} onChange={setOverride} error={overrideError} />
    <Field label={tx("Bitiş tarihi (isteğe bağlı)")} hint={tx("Boş bırakırsanız abonelik süresiz olur.")}>
      {(control) => <DatePicker id={control.id} describedBy={control['aria-describedby']} value={endsAt} onChange={setEndsAt} />}
    </Field>
  </FormDialog>
}
