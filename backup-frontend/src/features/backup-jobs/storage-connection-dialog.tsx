import { useEffect, useMemo, useState } from 'react'
import { tx, useLanguage } from '@/lib/i18n'
import { FormDialog } from '@/components/ui/form-dialog'
import { Notice } from '@/components/ui/notice'
import { activeSecretFields, configurationComplete, initialFieldValues, providerPayload, secretsComplete } from '@/features/storage-connections/descriptor-values'
import type { FieldValues } from '@/features/storage-connections/descriptor-values'
import { GoogleOAuthNotice } from '@/features/storage-connections/google-oauth-flow'
import { useCreateTenantConnection, useTenantConnectionOps, useTenantProviders } from '@/features/storage-connections/hooks'
import { ProviderFields } from '@/features/storage-connections/provider-form'
import type { ConnectionView } from '@/features/storage-connections/types'
import { useGoogleOAuth } from '@/features/storage-connections/use-google-oauth'
import { autoName, providerTitle, wizardProvider } from '@/features/storage-connections/wizard-providers'

export function StorageConnectionDialog({ providerType, onClose, onCreated }: {
  providerType: string
  onClose: () => void
  onCreated: (connection: ConnectionView) => void
}) {
  useLanguage()
  const providers = useTenantProviders()
  const create = useCreateTenantConnection()
  const ops = useTenantConnectionOps()
  const { start, connect, outcome } = useGoogleOAuth(ops)
  const descriptor = providers.data?.items.find(item => item.providerType === providerType)
  const provider = useMemo(() => descriptor && wizardProvider(descriptor), [descriptor])
  const [edits, setEdits] = useState<FieldValues>({})
  const [secret, setSecret] = useState<Record<string, string>>({})
  const [created, setCreated] = useState<ConnectionView | null>(null)
  const google = providerType === 'google-drive'
  const config = useMemo(() => provider ? { ...initialFieldValues(provider.configFields, {}, provider.providerType), ...edits } : {}, [provider, edits])
  const credentials = provider ? activeSecretFields(provider.providerType, config, provider.secretFields) : []
  const name = provider ? autoName(provider, config) : ''
  const ready = Boolean(provider) && name.trim() !== '' && configurationComplete(provider?.configFields ?? [], config) && secretsComplete(credentials, secret)

  useEffect(() => {
    if (google && created && outcome.status === 'connected') onCreated(created)
  }, [google, created, outcome, onCreated])

  function submit() {
    if (!provider || !ready || create.isPending) return
    if (created && google) { start(created); return }
    const input = providerPayload(provider, name, config, secret)
    create.mutate(input, {
      onSuccess: connection => {
        setSecret({})
        if (!google) { onCreated(connection); return }
        setCreated(connection)
        start(connection)
      },
    })
  }

  const submitLabel = google
    ? created ? tx('Google ile yeniden bağlan') : tx('Kaydet ve Google ile bağlan')
    : tx('Bağlantıyı ekle')

  return <FormDialog
    title={provider ? tx('{0} ekle', { '0': providerTitle(provider) }) : tx('Depolama hedefi ekle')}
    description={tx('Bağlantı burada oluşturulur ve sihirbaza seçili olarak döner.')}
    submitLabel={submitLabel}
    pendingLabel={tx('Ekleniyor…')}
    pending={create.isPending}
    error={create.error ?? connect.error}
    errorScope="storageConnection"
    onSubmit={submit}
    onClose={onClose}>
    {providers.isPending && <p role="status" className="text-sm text-muted-foreground">{tx('Sağlayıcılar yükleniyor…')}</p>}
    {!providers.isPending && !provider && <Notice tone="warning">{tx('Bu depolama sağlayıcısı şu anda kullanılamıyor.')}</Notice>}
    {provider && (google
      ? <div className="space-y-3">
        <p className="text-sm text-muted-foreground">{tx('Yedekler Google hesabınızdaki bir klasörde saklanır. Düğmeye bastığınızda bağlantı kaydedilir ve Google penceresi açılır. Google parolanızı burada girmeyin.')}</p>
        {created && <GoogleOAuthNotice outcome={outcome} />}
      </div>
      : <ProviderFields provider={provider} config={config} secret={secret} error={create.error}
        onConfig={(field, value) => setEdits(current => ({ ...current, [field]: value }))}
        onSecret={(field, value) => setSecret(current => ({ ...current, [field]: value }))} />)}
  </FormDialog>
}
