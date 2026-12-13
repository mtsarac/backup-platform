import { tx, useLanguage } from '@/lib/i18n'
import { Check, Circle } from 'lucide-react'
import { useId, type ReactNode } from 'react'
import { Field } from '@/components/ui/field'
import { PasswordInput } from '@/components/ui/password-input'
import { isCommonPassword } from '@/lib/common-passwords'
import { cn } from '@/lib/utils'

export const MIN_PASSWORD_LENGTH = 8

function Rule({ met, children }: { met: boolean; children: ReactNode }) {
  return <li role="listitem" aria-label={tx(met ? '{0} (karşılandı)' : '{0} (karşılanmadı)', { '0': String(children) })} className={cn('flex items-center gap-2 text-sm', met ? 'text-success' : 'text-muted-foreground')}>
    {met ? <Check aria-hidden="true" className="size-4 shrink-0" /> : <Circle aria-hidden="true" className="size-4 shrink-0" />}
    <span aria-hidden="true">{children}</span>
  </li>
}

export function PasswordField({ label, value, onChange, showRules = false, error, hint, required, autoComplete = 'new-password', id }: {
  label: ReactNode; value: string; onChange: (value: string) => void
  showRules?: boolean; error?: ReactNode; hint?: ReactNode; required?: boolean; autoComplete?: string; id?: string
}) {
  useLanguage()
  const rulesId = useId()
  const longEnough = value.length >= MIN_PASSWORD_LENGTH
  const notCommon = !isCommonPassword(value)
  return <Field id={id} label={label} hint={hint} error={error} required={required}>
    {(control) => <>
      <PasswordInput {...control} aria-describedby={showRules ? [control['aria-describedby'], rulesId].filter(Boolean).join(' ') : control['aria-describedby']} autoComplete={autoComplete} required={required} value={value} onChange={(event) => onChange(event.target.value)} />
      {showRules && <ul id={rulesId} aria-label={tx('Parola kuralları')} className="mt-2 space-y-1">
        <Rule met={longEnough}>{tx('En az 8 karakter')}</Rule>
        <Rule met={notCommon}>{tx('Yaygın bir parola değil')}</Rule>
      </ul>}
    </>}
  </Field>
}
