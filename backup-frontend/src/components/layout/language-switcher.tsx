import { useState } from 'react'
import { Languages } from 'lucide-react'
import { Button } from '@/components/ui/button'
import { ErrorNotice } from '@/components/ui/notice'
import { tx, useLanguage } from '@/lib/i18n'

const ACTIVE = 'font-bold text-primary underline decoration-2 underline-offset-4'
const failure = {
  what: 'Dil değiştirilemedi. Sayfayı yenileyip yeniden deneyin.',
  action: 'The language could not be changed. Reload the page and try again.',
}

export function LanguageSwitcher() {
  const { language, setLanguage } = useLanguage()
  const [failed, setFailed] = useState(false)
  const toggle = () => {
    setFailed(false)
    setLanguage(language === 'tr' ? 'en' : 'tr')?.catch(() => setFailed(true))
  }

  return <>
    <Button
      variant="ghost"
      size="sm"
      className="flex min-h-control items-center gap-1.5 px-2.5 font-medium text-xs text-muted-foreground hover:text-foreground"
      onClick={toggle}
      aria-label={`TR / EN: ${tx("Dili değiştir")}`}
      title={tx("Dili değiştir")}
    >
      <Languages className="size-4" />
      <span aria-current={language === 'tr' ? 'true' : undefined} className={language === 'tr' ? ACTIVE : undefined}>TR</span>
      <span aria-hidden="true">/</span>
      <span aria-current={language === 'en' ? 'true' : undefined} className={language === 'en' ? ACTIVE : undefined}>EN</span>
    </Button>
    {failed && <ErrorNotice {...failure} className="fixed inset-x-4 bottom-4 z-50 mx-auto max-w-xl bg-background text-left"
      control={<Button type="button" variant="outline" onClick={() => setFailed(false)}>{tx('Kapat')}</Button>} />}
  </>
}
