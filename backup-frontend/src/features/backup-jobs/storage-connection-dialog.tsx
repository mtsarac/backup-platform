import { useEffect, useMemo, useState } from 'react'
import { DesktopRequiredError, runDesktopAction } from '@/lib/desktop-only'
import { tx, useLanguage } from '@/lib/i18n'
import { FormDialog } from '@/components/ui/form-dialog'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { activeSecretFields, buildConfiguration, buildSecretValues, configurationComplete, hasSecretInput, initialFieldValues, providerPayload, secretsComplete } from '@/features/storage-connections/descriptor-values'
import type { FieldValues } from '@/features/storage-connections/descriptor-values'
import { GoogleOAuthNotice } from '@/features/storage-connections/google-oauth-flow'
import { saveConnectionDetails, useCreateTenantConnection, useTenantConnectionOps, useTenantProviders } from '@/features/storage-connections/hooks'
import { ProviderFields } from '@/features/storage-connections/provider-form'
import { NameRow } from '@/features/storage-connections/connection-wizard'
import { errorField } from '@/features/storage-connections/labels'
import type { ConnectionView } from '@/features/storage-connections/types'
import { useGoogleOAuth } from '@/features/storage-connections/use-google-oauth'
import { autoName, providerTitle, wizardProvider } from '@/features/storage-connections/wizard-providers'
import { ConnectionTestFailure } from '@/features/storage-connections/wizard-result'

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
  const [savedNames, setSavedNames] = useState<string[]>([])
  const [customName, setCustomName] = useState<string | null>(null)
  const [widthError, setWidthError] = useState<unknown>(null)
  const google = providerType === 'google-drive'
  const config = useMemo(() => provider ? { ...initialFieldValues(provider.configFields, {}, provider.providerType), ...edits } : {}, [provider, edits])
  const credentials = provider ? activeSecretFields(provider.providerType, config, provider.secretFields) : []
  const name = customName ?? (provider ? autoName(provider, config) : '')
  const ready = Boolean(provider) && name.trim() !== '' && configurationComplete(provider?.configFields ?? [], config)
    && (secretsComplete(credentials, secret)
      || (!hasSecretInput(buildSecretValues(credentials, secret)) && credentials.every(field => !field.required || savedNames.includes(field.name))))

  const test = ops.test.data?.test
  const testing = ops.test.isPending
  const failed = !testing && Boolean(created) && (test?.status === 'Failed' || Boolean(ops.test.error))
  const passed = !testing && Boolean(created) && test !== undefined && test.status !== 'Failed'
  const saving = create.isPending || ops.update.isPending || ops.setSecret.isPending || connect.isPending
  const error = create.error ?? ops.update.error ?? ops.setSecret.error ?? connect.error ?? widthError

  useEffect(() => {
    if (passed && created) onCreated(outcome.status === 'connected' ? outcome.account : created)
  }, [passed, created, onCreated])

  async function fix(connection: ConnectionView) {
    if (!provider) return
    const values = buildSecretValues(credentials, secret)
    ops.update.reset()
    ops.setSecret.reset()
    ops.test.reset()
    setWidthError(null)
    try {
      let saved = connection
      await runDesktopAction(async () => { saved = await saveConnectionDetails(ops, connection, { name: name.trim(), configuration: buildConfiguration(provider.configFields, config) }, values) })
      setSecret({})
      setCreated(saved)
      if (hasSecretInput(values)) setSavedNames(Object.keys(values))
      ops.test.mutate(saved)
    } catch (failure) {
      if (failure instanceof DesktopRequiredError) setWidthError(failure)
    }
  }

  function submit() {
    if (!provider || !ready || saving || testing) return
    if (created) {
      if (google) { ops.test.reset(); start(outcome.status === 'connected' ? outcome.account : created) }
      else void fix(created)
      return
    }
    const input = providerPayload(provider, name, config, secret)
    create.mutate(input, {
      onSuccess: connection => {
        setSecret({})
        setSavedNames(Object.keys(input.secret ?? {}))
        setCreated(connection)
        if (google) start(connection)
        else ops.test.mutate(connection)
      },
    })
  }

  const submitLabel = google
    ? created ? tx('Google ile yeniden bağlan') : tx('Kaydet ve Google ile bağlan')
    : created ? tx('Kaydet ve yeniden test et') : tx('Bağlantıyı ekle')

  return <FormDialog
    title={provider ? tx('{0} ekle', { '0': providerTitle(provider) }) : tx('Depolama hedefi ekle')}
    description={tx('Bağlantı burada oluşturulur ve sihirbaza seçili olarak döner.')}
    submitLabel={submitLabel}
    pendingLabel={testing ? tx('Bağlantı test ediliyor…') : tx('Ekleniyor…')}
    pending={saving || testing}
    disabled={!ready}
    error={error}
    errorScope="storageConnection"
    size={google ? 'lg' : 'xl'}
    onSubmit={submit}
    onClose={onClose}>
    {providers.isPending && <p role="status" className="text-sm text-muted-foreground">{tx('Sağlayıcılar yükleniyor…')}</p>}
    {providers.error && <ErrorNotice title={tx('Sağlayıcılar alınamadı')} error={providers.error} onRetry={() => void providers.refetch()} />}
    {!providers.isPending && !providers.error && !provider && <Notice tone="warning">{tx('Bu depolama sağlayıcısı şu anda kullanılamıyor.')}</Notice>}
    {provider && (google
      ? <div className="space-y-3">
        <p className="text-sm text-muted-foreground">{tx('Yedekler Google hesabınızdaki bir klasörde saklanır. Düğmeye bastığınızda bağlantı kaydedilir ve Google penceresi açılır. Google parolanızı burada girmeyin.')}</p>
        {created && <GoogleOAuthNotice outcome={outcome} />}
      </div>
      : <div className="grid items-start gap-5 sm:grid-cols-2">
        <ProviderFields provider={provider} config={config} secret={secret} error={error} savedNames={savedNames}
          onConfig={(field, value) => setEdits(current => ({ ...current, [field]: value }))}
          onSecret={(field, value) => setSecret(current => ({ ...current, [field]: value }))} />
      </div>)}
    {errorField(error) === 'name' && <NameRow name={name} editing invalid onEdit={() => setCustomName(name)} onChange={setCustomName} />}
    {failed && <ConnectionTestFailure test={test} google={google} />}
  </FormDialog>
}
