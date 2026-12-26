import { tx, useLanguage } from '@/lib/i18n'
import { useId, useState } from 'react'
import { CheckField } from '@/components/ui/check-field'
import { FormDialog } from '@/components/ui/form-dialog'
import { useSaveCredential, useVerifyInstance } from '@/features/discovery/hooks'
import type { DiscoveryInstanceDetail } from '@/features/discovery/types'
import { DatabaseLoginFields } from './database-login-fields'
import { loginErrors } from './database-login-validation'
import type { DatabaseLogin } from './types'
import { runDesktopAction } from '@/lib/desktop-only'

export function DiscoveryCredentialDialog({ instance, onClose, finalFocus }: { instance: DiscoveryInstanceDetail; onClose: () => void; finalFocus?: () => HTMLElement | null | undefined }) {
  useLanguage()
  const warningId = useId()
  const save = useSaveCredential(instance.id)
  const verify = useVerifyInstance()
  const isMssql = instance.engine === 'mssql'
  const hasStored = Boolean(instance.credential.credentialReference)
  const [login, setLogin] = useState<DatabaseLogin | null>(null)
  const [integrated, setIntegrated] = useState(instance.credential.integratedSecurity)
  const [encrypt, setEncrypt] = useState(instance.credential.encrypt)
  const [trust, setTrust] = useState(instance.credential.trustServerCertificate)
  const [submitted, setSubmitted] = useState(false)
  const usesPassword = !(isMssql && integrated)
  const errors = usesPassword && submitted ? loginErrors(login, hasStored) : undefined
  const pending = save.isPending || verify.isPending
  async function submit() {
    setSubmitted(true)
    if (usesPassword && loginErrors(login, hasStored)) return
    try {
      await runDesktopAction(async () => {
        await save.mutateAsync({
          credentialReference: usesPassword ? instance.credential.credentialReference : null,
          databaseLogin: usesPassword ? login : null,
          integratedSecurity: isMssql && integrated,
          encrypt,
          trustServerCertificate: trust,
        })
        await verify.mutateAsync(instance.id)
      })
      onClose()
    } catch {}
  }
  return <FormDialog
    title={tx("Veritabanı sunucusuna giriş")}
    description={tx("Veritabanlarını listelemek için bu sunucuda kullanılacak kullanıcı. Parola şifrelenerek saklanır ve bir daha gösterilmez.")}
    submitLabel={tx('Kaydet ve doğrula')}
    pendingLabel={tx('Doğrulanıyor…')}
    pending={pending}
    error={save.error ?? verify.error}
    onSubmit={submit}
    onClose={onClose}
    finalFocus={finalFocus}>
    {usesPassword && <DatabaseLoginFields idPrefix="wizard-credential" login={login} hasStored={hasStored} errors={errors} onChange={setLogin} />}
    {isMssql && <CheckField label={tx("Windows hesabıyla giriş yap")} checked={integrated} onChange={event => setIntegrated(event.target.checked)} />}
    <CheckField label={tx("Bağlantıyı şifrele")} checked={encrypt} onChange={event => { const next = event.target.checked; setEncrypt(next); if (!next) setTrust(false) }} />
    <div>
      <CheckField label={tx("Bu sunucunun sertifikasına yine de güven")} checked={encrypt && trust} disabled={!encrypt} aria-describedby={warningId} onChange={event => setTrust(event.target.checked)} />
      <p id={warningId} className="text-sm text-muted-foreground">{tx("Bu sunucunun kimliği doğrulanamaz; yalnızca kendi sunucunuz olduğundan eminseniz açın.")}</p>
    </div>
  </FormDialog>
}
