import { tx, useLanguage } from '@/lib/i18n'
import { useState } from 'react'
import { Field } from '@/components/ui/field'
import { ApiError } from '@/lib/api/client'
import { FormDialog } from '@/components/ui/form-dialog'
import { CheckField } from '@/components/ui/check-field'
import { TextInput } from '@/components/ui/text-input'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { accountingModeLabels } from '@/features/storage/labels'
import type { AccountingMode, QuotaPolicy, QuotaPolicyInput } from '@/features/storage/types'
import { useCreateQuotaPolicy, useUpdateQuotaPolicy } from './hooks'
import { Select } from '@/components/ui/text-input'
import { formatPercent } from '@/lib/format'

interface Props {
  policy?: QuotaPolicy
  onClose: () => void
}

export function QuotaPolicyDialog({ policy, onClose }: Props) {
  useLanguage()
  const isEditing = Boolean(policy)

  const [key, setKey] = useState(policy?.key ?? '')
  const [name, setName] = useState(policy?.name ?? '')
  const [accountingMode, setAccountingMode] = useState<AccountingMode>(policy?.accountingMode ?? 'LogicalArtifactBytes')
  const [warningThreshold, setWarningThreshold] = useState(policy?.warningThresholdPercent ?? 80)
  const [criticalThreshold, setCriticalThreshold] = useState(policy?.criticalThresholdPercent ?? 95)
  const [enabled, setEnabled] = useState(policy?.enabled ?? true)
  const [confirmation, setConfirmation] = useState<QuotaPolicyInput | null>(null)

  const create = useCreateQuotaPolicy()
  const update = useUpdateQuotaPolicy(policy?.policyId ?? '')

  const mutation = isEditing ? update : create

  function handleSubmit() {
    if (isEditing) {
      setConfirmation({
        name: name.trim(), accountingMode,
        warningThresholdPercent: Number(warningThreshold),
        criticalThresholdPercent: Number(criticalThreshold),
        enabled,
      })
    } else {
      create.mutate(
        {
          key: key.trim(),
          name: name.trim(),
          accountingMode,
          warningThresholdPercent: Number(warningThreshold),
          criticalThresholdPercent: Number(criticalThreshold),
          enabled,
        },
        { onSuccess: onClose },
      )
    }
  }

  const errField = mutation.error instanceof ApiError ? mutation.error.field : undefined
  if (confirmation && policy) return <ConfirmDialog destructive={false} open title={tx("Kota politikası değiştirilsin mi?")}
    consequence={{
      what: <div className="space-y-2">
        <p>{tx("“{0}” için uyarı eşiği {1} → {2}, kritik eşik {3} → {4} olur.", { "0": policy.name, "1": formatPercent(policy.warningThresholdPercent, { maximumFractionDigits: 0 }), "2": formatPercent(confirmation.warningThresholdPercent, { maximumFractionDigits: 0 }), "3": formatPercent(policy.criticalThresholdPercent, { maximumFractionDigits: 0 }), "4": formatPercent(confirmation.criticalThresholdPercent, { maximumFractionDigits: 0 }) })}</p>
        <p>{tx("Hesaplama modu: {0}", { "0": accountingModeLabels[confirmation.accountingMode] })}</p>
        {!confirmation.enabled && <p>{tx("Politika devre dışı kalır; bu politikaya bağlı çalışma alanları varsayılan politikaya geçer.")}</p>}
      </div>,
      who: policy.isDefault
        ? tx("Varsayılan “{0}” politikasını kullanan tüm çalışma alanları etkilenir: aboneliği olmayanlar ve planında etkin bir özel politika bulunmayanlar dahil. Kullanım hesapları ve yeni yedek başlatma kararları değişebilir.", { "0": policy.name })
        : tx("Planında “{0}” politikası seçili olan çalışma alanları ve kullanım kaydı bu politikayla hesaplanan çalışma alanları etkilenir. Kullanım hesapları ve yeni yedek başlatma kararları değişebilir.", { "0": policy.name }),
      reversible: tx("Politikayı tekrar düzenleyebilirsiniz. Kullanım yeniden hesaplanabilir; mevcut yedek dosyaları silinmez."),
    }}
    confirmLabel={tx("Kaydet")} pending={update.isPending} error={update.error}
    onClose={() => setConfirmation(null)}
    onConfirm={() => update.mutate(confirmation, { onSuccess: onClose })} />

  return (
    <FormDialog
      title={isEditing ? tx("Politikayı düzenle: {0}", { "0": policy?.name }) : tx('Yeni kota politikası')}
      description={isEditing ? tx('Değişiklikler bu politikayı kullanan tenant’ların kullanımını yeniden hesaplatabilir.') : tx('Kotayı hesaplama yöntemini ve kullanım eşiklerini tanımlayın.')}
      submitLabel={isEditing ? tx('Kaydet') : tx('Oluştur')}
      pendingLabel={isEditing ? tx('Kaydediliyor…') : tx('Oluşturuluyor…')}
      pending={mutation.isPending}
      disabled={!name.trim() || (!isEditing && !key.trim())}
      error={mutation.error}
      onSubmit={handleSubmit}
      onClose={onClose}
    >
      <fieldset className="space-y-4">
        <legend className="mb-3 text-sm font-semibold text-foreground">{tx("Kimlik ve durum")}</legend>
        {!isEditing && <Field label={tx("Politika anahtarı")} hint={tx("Benzersiz kimlik. Oluşturulduktan sonra değiştirilemez.")} required>
          {(control) => <TextInput {...control} value={key} maxLength={64} required aria-invalid={errField === 'key'} onChange={(event) => setKey(event.target.value)} placeholder={tx('ornek-politika-anahtari')} />}
        </Field>}
        <Field label={tx("Politika adı")} required>{(control) => <TextInput {...control} value={name} maxLength={100} required aria-invalid={errField === 'name'} onChange={(event) => setName(event.target.value)} />}</Field>
        <CheckField label={tx("Etkin politika (planlarda seçilebilir)")} checked={enabled} onChange={(event) => setEnabled(event.target.checked)} />
      </fieldset>
      <fieldset className="space-y-4 border-t border-border pt-4">
        <legend className="pt-4 text-sm font-semibold text-foreground">{tx("Hesaplama ve eşikler")}</legend>
        <div className="grid gap-4 sm:grid-cols-2">
          <Field label={tx("Hesaplama modu")}>{(control) => <Select {...control} value={accountingMode} onChange={(event) => setAccountingMode(event.target.value as AccountingMode)}>
            <option value="LogicalArtifactBytes">{tx("Logical (Artifact boyutu)")}</option><option value="PhysicalReplicaBytes">{tx("Physical (Replika kopyaları dahil)")}</option>
          </Select>}</Field>
          <Field label={tx("Warning Eşiği (%)")} required>{(control) => <TextInput {...control} type="number" min={1} max={99} value={warningThreshold} required onChange={(event) => setWarningThreshold(Number(event.target.value))} />}</Field>
          <Field label={tx("Critical Eşiği (%)")} required>{(control) => <TextInput {...control} type="number" min={1} max={100} value={criticalThreshold} required onChange={(event) => setCriticalThreshold(Number(event.target.value))} />}</Field>
        </div>
      </fieldset>
    </FormDialog>
  )
}
