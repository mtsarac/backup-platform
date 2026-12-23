import { useEffect, useRef, useState } from 'react'
import { QueryState } from '@/components/data/query-state'
import { Button } from '@/components/ui/button'
import { DesktopNotice, Notice } from '@/components/ui/notice'
import { Section, SettingRow, SettingRows } from '@/components/ui/section'
import { TechnicalDetails } from '@/components/ui/technical-details'
import { DiscardDialog, UnsavedChangesGuard } from '@/features/backup-jobs/discard-changes-link'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { actionName } from '@/lib/accessible-name'
import { platformOnlyMessage } from '@/lib/api/failure-messages'
import { tx, useLanguage } from '@/lib/i18n'
import { useTenantEncryption, useWrapKeys } from './hooks'
import { keyLabel, recoveryKeyDetails } from './key-text'
import { RecoveryKeyManager } from './tenant-recovery-key-section'
import { RotateKeyButton, WrapKeysSection } from './wrap-keys-section'

type Open = 'keys' | 'recovery'

export function TenantSecurity({ tenantId, tenantName, editable }: { tenantId: string; tenantName: string; editable: boolean }) {
  useLanguage()
  const large = useLargeScreen()
  const canEdit = editable && large
  const encryption = useTenantEncryption(tenantId)
  const keys = useWrapKeys(tenantId)
  const [open, setOpen] = useState<Open | null>(null)
  const [dirty, setDirty] = useState(false)
  const [discarding, setDiscarding] = useState(false)
  const openers = useRef(new Map<Open, HTMLButtonElement | null>())
  const last = useRef<Open | null>(null)
  useEffect(() => {
    if (!open && last.current) openers.current.get(last.current)?.focus()
    last.current = open
  }, [open])
  const close = () => {
    setDiscarding(false)
    setDirty(false)
    setOpen(null)
  }
  const opener = (name: Open, label: string, title: string) => <Button ref={(node) => { openers.current.set(name, node) }} variant="outline" size="sm" aria-label={actionName(label, title)} onClick={() => setOpen(name)}>{label}</Button>
  const data = encryption.data

  if (open) return <div className="space-y-4">
    <Button type="button" variant="ghost" onClick={() => dirty ? setDiscarding(true) : close()}>{tx('Vazgeç')}</Button>
    {!large && <DesktopNotice />}
    {open === 'keys'
      ? <WrapKeysSection tenantId={tenantId} tenantName={tenantName} editable={editable} />
      : data && <fieldset disabled={!large} className="min-w-0 space-y-4">
        <RecoveryKeyManager tenantId={tenantId} tenantName={tenantName} encryption={data} platformView onDirtyChange={setDirty} />
      </fieldset>}
    <UnsavedChangesGuard dirty={dirty} />
    <DiscardDialog open={discarding} title={tx('Değişiklikler kaydedilmedi')} onClose={() => setDiscarding(false)} onDiscard={close} />
  </div>

  const active = keys.data?.items.find((key) => key.state === 'Active')
  return <Section card title={tx('Yedek şifreleme')}>
    <div className="space-y-4">
      <SettingRows>
        <SettingRow name={tx('Şifreleme anahtarları')}
          value={keys.isPending ? tx('Yükleniyor…') : keys.error ? tx('Alınamadı') : active
            ? tx('{0}, {1} yedeği koruyor', { '0': keyLabel(active), '1': active.artifactCount })
            : keys.data.items.length ? tx('Etkin anahtar yok') : tx('Henüz şifreli yedek yok; ilk şifreli çalıştırmada anahtar oluşturulur.')}
          action={<>
            {canEdit && !keys.error && <RotateKeyButton tenantId={tenantId} tenantName={tenantName} size="sm" />}
            {Boolean(keys.data?.items.length) && opener('keys', tx('Yönet'), tx('Şifreleme anahtarları'))}
          </>} />
        {data && <>
          <SettingRow name={tx('Çalışma alanı kurtarma anahtarı')} value={data.tenantRecovery ? tx('Kurtarma anahtarı eklenmiş') : tx('Kurtarma anahtarı eklenmemiş')}
            action={canEdit && opener('recovery', tx('Değiştir'), tx('Çalışma alanı kurtarma anahtarı'))} />
          {data.platformRecovery.configured && <SettingRow name={tx('Platform kurtarma anahtarı')} value={tx('Platform kurtarma anahtarı hazır')} />}
        </>}
      </SettingRows>
      {keys.error && <QueryState forbiddenMessage={platformOnlyMessage} isPending={false} error={keys.error} />}
      <QueryState forbiddenMessage={() => tx('Tenant kurtarma anahtarını yalnızca bu çalışma alanının üyeleri görüntüleyebilir ve yönetebilir; platform yöneticisi yetkisi bunu kapsamaz.')} isPending={encryption.isPending} error={encryption.error}>
        {data && <>
          {data.wrapKey?.state === 'Retired' && <Notice tone="warning">{tx('Şifreli yedekler için anahtar desteği gerekiyor')}</Notice>}
          {!data.platformRecovery.configured && <Notice tone="warning">{tx('Platform kurtarma anahtarı yapılandırılmamış: yeni şifreli yedekler yalnızca uygulamanın anahtarıyla ve varsa çalışma alanının kurtarma anahtarıyla açılabilir. Uygulamanın anahtarı kaybolursa bu dosyalar açılamayabilir.')}</Notice>}
          <TechnicalDetails items={recoveryKeyDetails(data, true)} />
        </>}
      </QueryState>
    </div>
  </Section>
}
