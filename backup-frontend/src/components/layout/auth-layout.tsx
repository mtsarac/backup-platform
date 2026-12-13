import { PageHeader } from '@/components/ui/page-header'
import { tx, useLanguage } from '@/lib/i18n'
import type { ReactNode } from 'react'
import { BrandMark } from '@/components/ui/brand-mark'
import { LanguageSwitcher } from '@/components/layout/language-switcher'
import { ThemeToggle } from '@/components/layout/theme-toggle'

export function AuthLayout({ title, children }: { title: string; children: ReactNode }) {
  useLanguage()
  return <div className="min-h-svh bg-background">
    <a href="#main" className="sr-only focus:not-sr-only focus:fixed focus:left-3 focus:top-3 focus:z-50 focus:rounded-lg focus:bg-popover focus:px-4 focus:py-2 focus:ring-2 focus:ring-ring">{tx("Ana içeriğe geç")}</a>
    <div className="mx-auto flex w-full max-w-sm items-center justify-end gap-2 px-4 pt-4">
      <LanguageSwitcher />
      <ThemeToggle />
    </div>
    <main id="main" tabIndex={-1} className="mx-auto w-full max-w-sm space-y-6 px-4 pb-10 pt-8 outline-none focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-ring sm:pt-16">
      <BrandMark size="sm" />
      <PageHeader title={title} />
      {children}
    </main>
  </div>
}
