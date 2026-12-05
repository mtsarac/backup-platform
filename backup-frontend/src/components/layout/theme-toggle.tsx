import { tx, useLanguage } from '@/lib/i18n'
import { Monitor, Moon, Sun } from 'lucide-react'
import { Button } from '@/components/ui/button'
import { useTheme } from '@/hooks/use-theme'
import type { Theme } from '@/components/theme-context'

export function ThemeToggle() {
  useLanguage()
  const { theme, setTheme } = useTheme()
  const options: { value: Theme; label: string; icon: typeof Sun }[] = [
    { value: 'system', label: tx("Sistem teması"), icon: Monitor },
    { value: 'light', label: tx("Açık tema"), icon: Sun },
    { value: 'dark', label: tx("Koyu tema"), icon: Moon },
  ]
  return <div role="group" aria-label={tx("Tema")} className="flex items-center gap-1">
    {options.map(({ value, label, icon: Icon }) => <Button key={value} variant={theme === value ? 'secondary' : 'ghost'} size="icon" aria-label={label} title={label} aria-pressed={theme === value} onClick={() => setTheme(value)}><Icon aria-hidden="true" /></Button>)}
  </div>
}
