import { tx, useLanguage } from '@/lib/i18n'
import { useState } from 'react'
import { Field } from '@/components/ui/field'
import { ApiError } from '@/lib/api/client'
import { FormDialog } from '@/components/ui/form-dialog'
import { Notice } from '@/components/ui/notice'
import { CheckField } from '@/components/ui/check-field'
import { TextInput, TextArea } from '@/components/ui/text-input'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { accountingModeLabels, enforcementModeLabels, scopeLabels } from '@/features/storage/labels'
import { parseQuotaScopeLabels, parseStorageConnectionIds, type ScopeValuesResult } from '@/features/storage/scope-input'
import { QuotaConnectionPicker } from '@/features/storage-connections/quota-connection-picker'
import type { AccountingMode, EnforcementMode, QuotaPolicy, QuotaPolicyInput, ScopeKind, ScopeSelector } from '@/features/storage/types'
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
  const [enforcementMode, setEnforcementMode] = useState<EnforcementMode>(policy?.enforcementMode ?? 'BlockNewBackups')
  const [warningThreshold, setWarningThreshold] = useState(policy?.warningThresholdPercent ?? 80)
  const [criticalThreshold, setCriticalThreshold] = useState(policy?.criticalThresholdPercent ?? 95)
  const [enabled, setEnabled] = useState(policy?.enabled ?? true)

  const initialScope = policy?.includedStorageScopes?.[0]
  const [scopeKind, setScopeKind] = useState<ScopeKind>(initialScope?.kind ?? 'all')
  const [providerTypes, setProviderTypes] = useState<string>((initialScope?.kind === 'providerType' ? initialScope.values ?? [] : ['central']).join(', '))
  const [ownershipTypes, setOwnershipTypes] = useState<string[]>(initialScope?.kind === 'ownershipType' ? initialScope.values ?? ['PlatformManaged'] : ['PlatformManaged'])
  const [quotaScopes, setQuotaScopes] = useState<string>((initialScope?.kind === 'quotaScope' ? initialScope.values ?? [] : ['managed']).join(', '))
  const [connectionIds, setConnectionIds] = useState<string>((initialScope?.kind === 'storageConnection' ? initialScope.values ?? [] : []).join('\n'))
  const [scopeError, setScopeError] = useState<string | null>(null)
  const [confirmation, setConfirmation] = useState<QuotaPolicyInput | null>(null)

  const create = useCreateQuotaPolicy()
  const update = useUpdateQuotaPolicy(policy?.policyId ?? '')

  const mutation = isEditing ? update : create

  function toggleOwnership(val: 'PlatformManaged' | 'TenantManaged') {
    setOwnershipTypes((prev) =>
      prev.includes(val) ? prev.filter((item) => item !== val) : [...prev, val],
    )
  }

  function handleSubmit() {
    setScopeError(null)
    let includedStorageScopes: ScopeSelector[]

    if (scopeKind === 'all') {
      includedStorageScopes = [{ kind: 'all' }]
    } else if (scopeKind === 'providerType') {
      const providers = providerTypes
        .split(',')
        .map((p) => p.trim().toLowerCase())
        .filter((p) => p.length > 0)
      if (providers.length === 0) {
        setScopeError(tx('En az bir provider türü girmelisiniz (örn. central, local).'))
        return
      }
      includedStorageScopes = [{ kind: 'providerType', values: providers }]
    } else if (scopeKind === 'ownershipType') {
      if (ownershipTypes.length === 0) {
        setScopeError(tx('En az bir sahiplik türü seçmelisiniz.'))
        return
      }
      includedStorageScopes = [{ kind: 'ownershipType', values: ownershipTypes }]
    } else if (scopeKind === 'quotaScope' || scopeKind === 'storageConnection') {
      const parsed: ScopeValuesResult = scopeKind === 'quotaScope' ? parseQuotaScopeLabels(quotaScopes) : parseStorageConnectionIds(connectionIds)
      if (!parsed.ok) {
        setScopeError(parsed.error)
        return
      }
      includedStorageScopes = [{ kind: scopeKind, values: parsed.values }]
    } else {
      includedStorageScopes = [{ kind: 'all' }]
    }
    includedStorageScopes.push(...(policy?.includedStorageScopes?.slice(1) ?? []))

    if (isEditing) {
      setConfirmation({
        name: name.trim(), accountingMode, enforcementMode,
        warningThresholdPercent: Number(warningThreshold),
        criticalThresholdPercent: Number(criticalThreshold),
        enabled, includedStorageScopes,
      })
    } else {
      create.mutate(
        {
          key: key.trim(),
          name: name.trim(),
          accountingMode,
          enforcementMode,
          warningThresholdPercent: Number(warningThreshold),
          criticalThresholdPercent: Number(criticalThreshold),
          enabled,
          includedStorageScopes,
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
        <p>{tx("Hesaplama: {0}. Sınırda yapılacak işlem: {1}. Kapsam: {2}.", { "0": accountingModeLabels[confirmation.accountingMode], "1": enforcementModeLabels[confirmation.enforcementMode], "2": scopeLabels(confirmation.includedStorageScopes).join('; ') })}</p>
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
      description={isEditing ? tx('Değişiklikler bu politikayı kullanan tenant’ların kullanımını yeniden hesaplatabilir. Ek kapsam seçicileri korunur.') : tx('Kotaya dahil edilen depolama alanlarını, kullanım eşiklerini ve yeni Backup davranışını tanımlayın.')}
      submitLabel={isEditing ? tx('Kaydet') : tx('Oluştur')}
      pendingLabel={isEditing ? tx('Kaydediliyor…') : tx('Oluşturuluyor…')}
      pending={mutation.isPending}
      disabled={!name.trim() || (!isEditing && !key.trim())}
      error={mutation.error}
      onSubmit={handleSubmit}
      onClose={onClose}
    >
      <Notice tone="info" title={tx("Sonlu paketlerde kapsam ve uygulama modu limiti gevşetmez")}>{tx("Sonlu paketi olan çalışma alanlarında tüm depolama hedefleri sayılır ve limit her zaman engelleyicidir. Bu politika ayarları yalnızca sınırsız paketlerin kullanım hesabını belirler.")}</Notice>
      {scopeError && <p role="alert" className="text-sm text-error">{scopeError}</p>}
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
          <Field label={tx("Uygulama modu")}>{(control) => <Select {...control} value={enforcementMode} onChange={(event) => setEnforcementMode(event.target.value as EnforcementMode)}>
            <option value="BlockNewBackups">{tx("BlockNewBackups (Yeni backup engellenir)")}</option><option value="WarnOnly">{tx("WarnOnly (Yalnızca uyar)")}</option><option value="None">{tx("None (Uygulanmaz)")}</option>
          </Select>}</Field>
          <Field label={tx("Warning Eşiği (%)")} required>{(control) => <TextInput {...control} type="number" min={1} max={99} value={warningThreshold} required onChange={(event) => setWarningThreshold(Number(event.target.value))} />}</Field>
          <Field label={tx("Critical Eşiği (%)")} required>{(control) => <TextInput {...control} type="number" min={1} max={100} value={criticalThreshold} required onChange={(event) => setCriticalThreshold(Number(event.target.value))} />}</Field>
        </div>
      </fieldset>
      <fieldset className="space-y-4 border-t border-border pt-4">
        <legend className="pt-4 text-sm font-semibold text-foreground">{tx("Depolama kapsamı")}</legend>
        <Field label={tx("Depolama kapsamı")}>{(control) => <Select {...control} value={scopeKind} onChange={(event) => { setScopeKind(event.target.value as ScopeKind); setScopeError(null) }}>
          <option value="all">{tx("Tüm depolama alanları (All)")}</option><option value="providerType">{tx("Provider Türü (ProviderType - örn. central, local)")}</option><option value="ownershipType">{tx("Sahiplik Türü (OwnershipType - PlatformManaged / TenantManaged)")}</option><option value="quotaScope">{tx("Kota Kapsamı (QuotaScope - örn. managed, tenant)")}</option><option value="storageConnection">{tx("Depolama bağlantısı")}</option>
        </Select>}</Field>
        {scopeKind === 'all' && <p className="text-sm text-muted-foreground">{tx("Tüm replikalar ve depolama sağlayıcıları kotaya dahil edilir.")}</p>}
        {scopeKind === 'providerType' && <Field label={tx("Provider Anahtarları (virgülle ayırın):")} hint={<>{tx("Desteklenen sistem provider anahtarları:")}{' '}<code>central</code>, <code>local</code>.</>}>
          {(control) => <TextInput {...control} value={providerTypes} onChange={(event) => setProviderTypes(event.target.value)} placeholder="central, local" />}
        </Field>}
        {scopeKind === 'ownershipType' && <div className="space-y-2 text-sm"><p className="text-muted-foreground">{tx("Dahil edilecek sahiplik türleri:")}</p><div className="space-y-2">
          <CheckField label={tx("PlatformManaged (Platform yönetimli / central)")} checked={ownershipTypes.includes('PlatformManaged')} onChange={() => toggleOwnership('PlatformManaged')} />
          <CheckField label={tx("TenantManaged (Tenant yönetimli / local)")} checked={ownershipTypes.includes('TenantManaged')} onChange={() => toggleOwnership('TenantManaged')} />
        </div></div>}
        {scopeKind === 'quotaScope' && <Field label={tx("Kota kapsamı etiketleri (virgülle ayırın):")} hint={tx("Bir depolama bağlantısının kota kapsamı etiketiyle eşleşir. Küçük harf, rakam ve “-”; her etiket 1-64 karakter.")}>
          {(control) => <TextInput {...control} value={quotaScopes} onChange={(event) => setQuotaScopes(event.target.value)} placeholder="managed, tenant" aria-invalid={scopeError !== null} />}
        </Field>}
        {scopeKind === 'storageConnection' && <div className="space-y-3">
          <QuotaConnectionPicker values={connectionIds.split(/[,\n]+/).map(value => value.trim()).filter(Boolean)} onChange={(selected) => setConnectionIds(selected.join('\n'))} invalid={scopeError !== null} />
          <Field label={tx("Depolama bağlantısı kimlikleri (her satıra veya virgülle bir GUID):")}>{(control) => <TextArea {...control} className="h-24 font-mono" value={connectionIds} onChange={(event) => setConnectionIds(event.target.value)} placeholder={'3f2b8c1e-0d4a-4b6e-9a7c-5e1d2f3a4b5c\n11111111-2222-3333-4444-555555555555'} aria-invalid={scopeError !== null} />}</Field>
        </div>}
      </fieldset>
    </FormDialog>
  )
}
