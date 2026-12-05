import { useEffect } from 'react'
import { tx, useLanguage } from '@/lib/i18n'

export function usePageTitle(title?: string) {
  const { language } = useLanguage()
  useEffect(() => {
    document.title = title ? `${title} · ${tx("backup-platform")}` : tx("backup-platform")
  }, [title, language])
}
