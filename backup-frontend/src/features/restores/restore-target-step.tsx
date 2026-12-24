import { tx, useLanguage } from '@/lib/i18n'
import { RadioField } from '@/components/ui/radio-field'
import { CheckField } from '@/components/ui/check-field'
import { TextInput } from '@/components/ui/text-input'
import { StoredLoginPanel } from './stored-login-panel'
import type { RestoreTarget } from './types'

interface RestoreTargetStepProps {
  tenantId: string
  instancePrefix: string
  isPg: boolean
  engineName: string
  ownTarget: RestoreTarget | undefined
  selectedAgentId: string
  targetType: 'own' | 'other'
  otherTarget: RestoreTarget
  invalidateDiscovery: () => void
  setTargetType: (type: 'own' | 'other') => void
  changeOtherTarget: (value: RestoreTarget) => void
  onLoginPendingChange: (pending: boolean) => void
}

export function RestoreTargetStep({ tenantId, instancePrefix, isPg, engineName, ownTarget, selectedAgentId, targetType, otherTarget, invalidateDiscovery, setTargetType, changeOtherTarget, onLoginPendingChange }: RestoreTargetStepProps) {
  useLanguage()
  const needsLogin = isPg || !otherTarget.integratedSecurity
  return (
    <fieldset className="space-y-3">
        <legend className="mb-2 text-sm font-medium">{tx("{0} sunucusu", { "0": engineName })}</legend>
        <div className="flex flex-wrap gap-4 text-sm">
          <RadioField label={ownTarget ? tx("Yedeğin alındığı sunucu ({0})", { "0": `${ownTarget.host}${ownTarget.port ? `:${ownTarget.port}` : ''}` }) : tx("Yedeğin alındığı sunucu")} name="targetType"
              checked={targetType === 'own'}
              onChange={() => { invalidateDiscovery(); setTargetType('own') }}
              disabled={!ownTarget} />
          <RadioField label={tx("Başka sunucu")} name="targetType"
              checked={targetType === 'other'}
              onChange={() => { invalidateDiscovery(); setTargetType('other') }} />
        </div>

        {targetType === 'other' && (
          <div className="grid gap-3 sm:grid-cols-2">
            <div className="sm:col-span-2">
              <label htmlFor={`${instancePrefix}-host`} className="block text-sm font-medium">{isPg ? tx('PostgreSQL Host') : tx('Host / Instance')}<span aria-hidden="true" className="text-error"> *</span></label>
              <TextInput
                id={`${instancePrefix}-host`}
                value={otherTarget.host}
                onChange={(e) => changeOtherTarget({ ...otherTarget, host: e.target.value, databaseCredentialReference: null })}
                placeholder={isPg ? 'localhost' : tx('localhost veya SQLSERVER')}
              />
            </div>
            {!isPg && <CheckField label={tx("Kullanıcı adı ve parola gerekiyor")} className="sm:col-span-2" checked={!otherTarget.integratedSecurity} onChange={(e) => changeOtherTarget({ ...otherTarget, integratedSecurity: !e.target.checked, databaseCredentialReference: null })} />}
            <CheckField label={tx("Bağlantıyı şifrele")} className="sm:col-span-2" checked={otherTarget.encrypt} onChange={(e) => changeOtherTarget({ ...otherTarget, encrypt: e.target.checked })} />
            {needsLogin && <StoredLoginPanel tenantId={tenantId} agentId={selectedAgentId} idPrefix={`${instancePrefix}-login`} host={otherTarget.host} reference={otherTarget.databaseCredentialReference} onPendingChange={onLoginPendingChange} onStored={(reference) => changeOtherTarget({ ...otherTarget, databaseCredentialReference: reference })} />}
          </div>
        )}
    </fieldset>
  )
}
