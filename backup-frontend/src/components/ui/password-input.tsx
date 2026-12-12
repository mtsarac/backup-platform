import { tx, useLanguage } from '@/lib/i18n'
import { Eye, EyeOff } from 'lucide-react'
import { useState, type ComponentProps } from 'react'
import { Button } from '@/components/ui/button'
import { TextInput } from '@/components/ui/text-input'
import { cn } from '@/lib/utils'

export function PasswordInput({ className, type: _type, disabled, id, ref, ...props }: ComponentProps<'input'>) {
  useLanguage()
  const [visible, setVisible] = useState(false)
  return <div className="relative">
    <TextInput {...props} ref={ref} id={id} type={visible ? 'text' : 'password'} disabled={disabled} className={cn('pr-12', className)} />
    <Button type="button" variant="ghost" size="icon" className="absolute right-1 top-1/2 -translate-y-1/2" disabled={disabled} aria-label={visible ? tx('Şifreyi gizle') : tx('Şifreyi göster')} aria-pressed={visible} aria-controls={id} onClick={() => setVisible((value) => !value)}>
      {visible ? <EyeOff aria-hidden="true" /> : <Eye aria-hidden="true" />}
    </Button>
  </div>
}
