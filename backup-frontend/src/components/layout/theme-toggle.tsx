import { tx, useLanguage } from '@/lib/i18n'
import { Monitor, Moon, Sun } from 'lucide-react'
import { Button } from '@/components/ui/button'
import { useTheme } from '@/hooks/use-theme'
import type { Theme } from '@/components/theme-context'

const NEXT: Record<Theme, Theme> = { system: 'light', light: 'dark', dark: 'system' }

export function ThemeToggle() {
  useLanguage()
  const { theme, setTheme } = useTheme()
  const labels: Record<Theme, string> = {
    system: tx("Tema: Sistem. Açık temaya geç"),
    light: tx("Tema: Açık. Koyu temaya geç"),
    dark: tx("Tema: Koyu. Sistem temasına geç"),
  }
  const Icon = { system: Monitor, light: Sun, dark: Moon }[theme]
  return <Button variant="ghost" size="icon" aria-label={labels[theme]} title={labels[theme]} onClick={() => setTheme(NEXT[theme])}><Icon aria-hidden="true" /></Button>
}
