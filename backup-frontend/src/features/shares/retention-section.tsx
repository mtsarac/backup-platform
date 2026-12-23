import { useState, type FormEvent } from 'react'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import { Field } from '@/components/ui/field'
import { DesktopNotice, Notice } from '@/components/ui/notice'
import { Section } from '@/components/ui/section'
import { TextInput } from '@/components/ui/text-input'
import { useAuditRetention, useUpdateAuditRetention } from './hooks'
import { tx, useLanguage } from '@/lib/i18n'
import { useLargeScreen } from '@/hooks/use-large-screen'

export function RetentionSection() {
  useLanguage()
  const large = useLargeScreen()
  const [retentionOverride, setRetentionOverride] = useState<string | null>(null)
  const [retentionError, setRetentionError] = useState<string | null>(null)
  const retentionQuery = useAuditRetention()
  const updateRetention = useUpdateAuditRetention()
  const retentionValue = retentionOverride ?? String(retentionQuery.data?.retentionDays ?? 365)

  function handleRetentionSubmit(event: FormEvent) {
    event.preventDefault()
    if (!large) return
    setRetentionError(null)
    const days = Number(retentionValue)
    if (!Number.isInteger(days) || days < 1 || days > 36500) {
      setRetentionError(tx('Saklama süresi en az 1 gün olmalıdır.'))
      return
    }
    updateRetention.mutate(days, {
      onSuccess: (updated) => {
        setRetentionOverride(String(updated.retentionDays))
      },
    })
  }
  return <Card padding="lg">
    <Section
      title={tx('Denetim ve paylaşım geçmişi saklama süresi')}
      description={tx('Paylaşım geçmişi ve denetim kayıtlarının sistem genelinde saklanma süresi (varsayılan 365 gün).')}
      actions={large ? <>
        <Button type="submit" form="audit-retention-form" disabled={updateRetention.isPending}>{updateRetention.isPending ? tx('Kaydediliyor…') : tx('Saklama süresini kaydet')}</Button>
        <Button type="button" variant="ghost" disabled={updateRetention.isPending} onClick={() => { setRetentionOverride(null); setRetentionError(null) }}>{tx('Vazgeç')}</Button>
      </> : undefined}
    >
      {large ? <form id="audit-retention-form" onSubmit={handleRetentionSubmit} noValidate className="space-y-4">
        <Field label={tx('Saklama süresi (gün)')} error={retentionError ?? undefined}>
          {(control) => (
            <TextInput
              {...control}
              type="number"
              min={1}
              max={36500}
              step={1}
              value={retentionValue}
              onChange={(e) => setRetentionOverride(e.target.value)}
            />
          )}
        </Field>
        {updateRetention.isSuccess && (
          <Notice tone="success">{tx('Saklama süresi güncellendi.')}</Notice>
        )}
      </form> : <div className="space-y-2 text-sm">
        <p className="text-foreground">{tx('Saklama süresi (gün)')}: {retentionValue}</p>
        <DesktopNotice />
      </div>}
    </Section>
  </Card>
}
