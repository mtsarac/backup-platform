import { Link } from 'react-router-dom'
import { BrandMark } from '@/components/ui/brand-mark'
import { buttonVariants } from '@/components/ui/button-variants'
import { Section } from '@/components/ui/section'
import { LanguageSwitcher } from '@/components/layout/language-switcher'
import { PageHeader } from '@/components/ui/page-header'
import { ROUTES } from '@/lib/routes'
import { tx, useLanguage } from '@/lib/i18n'

const PLANS_GB = [1, 2, 5, 20, 50] as const

export function ProductPage() {
  useLanguage()
  return <div className="min-h-screen bg-background text-foreground">
    <header className="border-b border-border">
      <div className="mx-auto flex max-w-5xl flex-wrap items-center justify-between gap-3 px-4 py-3">
        <BrandMark size="sm" />
        <nav aria-label={tx("Ana gezinme")} className="flex flex-wrap items-center gap-2">
          <LanguageSwitcher />
          <Link className={buttonVariants({ variant: 'ghost', className: 'min-h-11' })} to={ROUTES.LOGIN}>{tx("Giriş yap")}</Link>
          <a className={buttonVariants({ className: 'min-h-11' })} href="#demo">{tx("Demo talep et")}</a>
        </nav>
      </div>
    </header>
    <main className="mx-auto max-w-5xl space-y-10 px-4 py-12">
      <PageHeader
        title={tx("Veritabanı yedeklerinizi tek yerden yönetin")}
        description={tx("Bilgisayarlarınızdaki veritabanlarını ve dosyaları düzenli olarak yedekleyin, gerektiğinde geri yükleyin ve her yedeğin durumunu izleyin.")}
      />
      <Section title={tx("Planlar")} description={tx("İhtiyacınıza uygun depolama alanını seçin.")}>
        <ul className="flex flex-wrap gap-6 py-3">
          {PLANS_GB.map(gb => <li key={gb}>{gb} GB</li>)}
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
