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
      <h1 className="space-y-2 text-2xl font-semibold text-foreground">
        {messages.map(message => <span key={message.lang} lang={message.lang} className="block">{message.title}</span>)}
      </h1>
      {messages.map(message => <p key={message.lang} lang={message.lang} className="text-muted-foreground">{message.body}</p>)}
      <Button onClick={() => reloadWithLanguage(language)}>{retry}</Button>
    </div>
  </main>
}
