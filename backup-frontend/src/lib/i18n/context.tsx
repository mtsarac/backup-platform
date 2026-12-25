import { useLayoutEffect, useMemo, useSyncExternalStore, type ReactNode } from 'react'
import { LanguageContext, type LanguageContextValue } from './context-def'
import { LanguageLoadError } from './load-error'
import { changeLanguage, currentLanguage, failedLanguage, subscribeLanguage, syncLanguagePreference } from './runtime'

export function LanguageProvider({ children }: { children: ReactNode }) {
  const language = useSyncExternalStore(subscribeLanguage, currentLanguage, () => 'tr' as const)
  const failed = useSyncExternalStore(subscribeLanguage, failedLanguage)
  useLayoutEffect(syncLanguagePreference, [])
  useLayoutEffect(() => { document.documentElement.lang = language }, [language])
  const value = useMemo<LanguageContextValue>(() => ({ language, setLanguage: changeLanguage }), [language])
  return <LanguageContext.Provider value={value}>{failed ? <LanguageLoadError language={failed} /> : children}</LanguageContext.Provider>
}
