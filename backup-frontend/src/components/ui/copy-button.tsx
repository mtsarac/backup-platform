import { tx, useLanguage } from '@/lib/i18n'
import { useState } from 'react'
import { Check, Copy } from 'lucide-react'
import { Button } from '@/components/ui/button'

export function CopyButton({ value, label, iconOnly = false }: { value: string; label: string; iconOnly?: boolean }) {
  useLanguage()
  const [state, setState] = useState<'idle' | 'copied' | 'failed'>('idle')
  async function copy() {
    try { await navigator.clipboard.writeText(value); setState('copied') } catch { setState('failed') }
    window.setTimeout(() => setState('idle'), 2500)
  }
  const Icon = state === 'copied' ? Check : Copy
  if (iconOnly) return <Button type="button" variant="ghost" size="icon" aria-label={label} disabled={!value} onClick={() => void copy()}>
    <Icon aria-hidden="true" className="size-4" />
  </Button>
  return <Button type="button" variant="outline" size="sm" aria-label={label} disabled={!value} onClick={() => void copy()}>
    <Icon aria-hidden="true" className="size-4" />
    {state === 'copied' ? tx('Kopyalandı') : state === 'failed' ? tx('Kopyalanamadı') : tx('Kopyala')}
  </Button>
}
