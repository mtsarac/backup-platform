import { Button } from '@/components/ui/button'
import { reloadWithLanguage } from './runtime'
import type { SupportedLanguage } from './types'

const messages = [
  { lang: 'tr', title: 'Dil dosyası yüklenemedi.', body: 'Sayfayı yeniden yükleyin; sürerse destek ekibine bildirin.' },
  { lang: 'en', title: 'The language file could not be loaded.', body: 'Reload the page; if it keeps failing, tell the support team.' },
]
const retry = 'Yeniden dene / Retry'

export function LanguageLoadError({ language }: { language: SupportedLanguage }) {
  return <main className="flex min-h-svh items-center justify-center bg-muted">
    <div role="alert" className="mx-auto max-w-lg space-y-4 p-6 text-center">
      {messages.map(message => <div key={message.lang} lang={message.lang} className="space-y-2">
        <h1 className="text-2xl font-semibold text-foreground">{message.title}</h1>
        <p className="text-muted-foreground">{message.body}</p>
      </div>)}
      <Button onClick={() => reloadWithLanguage(language)}>{retry}</Button>
    </div>
  </main>
}
