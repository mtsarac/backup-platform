import { Link } from 'react-router-dom'
import { BrandMark } from '@/components/ui/brand-mark'
import { buttonVariants } from '@/components/ui/button-variants'
import { Section } from '@/components/ui/section'
import { LanguageSwitcher } from '@/components/layout/language-switcher'
import { usePageTitle } from '@/hooks/use-page-title'
import { ROUTES } from '@/lib/routes'
import { tx, useLanguage } from '@/lib/i18n'

const PLANS_GB = [1, 2, 5, 20, 50] as const

export function ProductPage() {
  useLanguage()
  usePageTitle()
  return <div className="min-h-screen bg-background text-foreground">
    <header className="border-b border-border">
      <div className="mx-auto flex max-w-5xl flex-wrap items-center justify-between gap-3 px-4 py-3">
        <BrandMark size="sm" />
        <nav aria-label={tx("Ana gezinme")} className="flex flex-wrap items-center gap-2">
          <LanguageSwitcher />
          <Link className={buttonVariants({ variant: 'ghost' })} to={ROUTES.LOGIN}>{tx("Giriş yap")}</Link>
          <a className={buttonVariants()} href="#demo">{tx("Demo talep et")}</a>
        </nav>
      </div>
    </header>
    <main className="mx-auto max-w-5xl space-y-10 px-4 py-12">
      <div className="max-w-2xl space-y-3">
        <h1 className="text-3xl font-semibold">{tx("Veritabanı yedeklerinizi tek yerden yönetin")}</h1>
        <p className="text-muted-foreground">{tx("Bilgisayarlarınızdaki veritabanlarını ve dosyaları düzenli olarak yedekleyin, gerektiğinde geri yükleyin ve her yedeğin durumunu izleyin.")}</p>
      </div>
      <Section title={tx("Planlar")} description={tx("İhtiyacınıza uygun depolama alanını seçin.")}>
        <ul className="grid grid-cols-2 gap-3 sm:grid-cols-5">
          {PLANS_GB.map(gb => <li key={gb} className="rounded-lg border border-border px-4 py-3 text-lg font-semibold">{gb} GB</li>)}
        </ul>
      </Section>
      <div id="demo" className="scroll-mt-6">
        <Section title={tx("Demo talebi")}>
          <p className="text-sm text-muted-foreground">{tx("Ürünü denemek için demo talep edebilirsiniz.")}</p>
        </Section>
      </div>
    </main>
  </div>
}
