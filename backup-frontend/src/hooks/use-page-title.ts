import { useEffect } from 'react'
import { useLanguage } from '@/lib/i18n'

export function usePageTitle(title?: string) {
  const { language } = useLanguage()
  useEffect(() => {
    document.title = title ? `${title} · backup-platform` : 'backup-platform'
  }, [title, language])
}
