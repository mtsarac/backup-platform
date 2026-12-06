import { Languages } from 'lucide-react'
import { Button } from '@/components/ui/button'
import { tx, useLanguage } from '@/lib/i18n'

const ACTIVE = 'font-bold text-primary underline decoration-2 underline-offset-4'

export function LanguageSwitcher() {
  const { language, setLanguage } = useLanguage()

  return (
    <Button
      variant="ghost"
      size="sm"
      className="flex min-h-control items-center gap-1.5 px-2.5 font-medium text-xs text-muted-foreground hover:text-foreground"
      onClick={() => setLanguage(language === 'tr' ? 'en' : 'tr')}
      aria-label={`TR / EN: ${tx("Dili değiştir")}`}
      title={tx("Dili değiştir")}
    >
      <Languages className="size-4" />
      <span aria-current={language === 'tr' ? 'true' : undefined} className={language === 'tr' ? ACTIVE : undefined}>TR</span>
      <span aria-hidden="true">/</span>
      <span aria-current={language === 'en' ? 'true' : undefined} className={language === 'en' ? ACTIVE : undefined}>EN</span>
    </Button>
  )
}
