import { useId } from 'react'
import { tx, useLanguage } from '@/lib/i18n'
import { CheckField } from '@/components/ui/check-field'

export function CertificateTrustField({ checked, encrypt, onChange }: { checked: boolean; encrypt: boolean; onChange: (trust: boolean) => void }) {
  useLanguage()
  const warningId = useId()
  return <div className="space-y-1">
    <CheckField label={tx('Bu sunucunun sertifikasına yine de güven')} checked={encrypt && checked} disabled={!encrypt} aria-describedby={warningId}
      onChange={event => onChange(event.target.checked)} />
    <p id={warningId} className="text-sm text-muted-foreground">{tx('Bu sunucunun kimliği doğrulanamaz; yalnızca kendi sunucunuz olduğundan eminseniz açın.')}</p>
  </div>
}
