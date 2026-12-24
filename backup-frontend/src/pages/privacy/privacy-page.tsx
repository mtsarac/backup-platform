import { Link } from 'react-router-dom'
import { BrandMark } from '@/components/ui/brand-mark'
import { buttonVariants } from '@/components/ui/button-variants'
import { Notice } from '@/components/ui/notice'
import { PageHeader } from '@/components/ui/page-header'
import { Section } from '@/components/ui/section'
import { LanguageSwitcher } from '@/components/layout/language-switcher'
import { ThemeToggle } from '@/components/layout/theme-toggle'
import { ROUTES } from '@/lib/routes'
import { tx, useLanguage } from '@/lib/i18n'

export function PrivacyPage() {
  useLanguage()
  return <div className="min-h-screen bg-background text-foreground">
    <header className="border-b border-border">
      <div className="mx-auto flex max-w-5xl flex-wrap items-center justify-between gap-3 px-4 py-3">
        <Link to={ROUTES.DASHBOARD}><BrandMark size="sm" /></Link>
        <nav aria-label={tx("Ana gezinme")} className="flex flex-wrap items-center gap-2">
          <LanguageSwitcher />
          <ThemeToggle />
          <Link className={buttonVariants({ variant: 'ghost', className: 'min-h-11' })} to={ROUTES.LOGIN}>{tx("Giriş yap")}</Link>
        </nav>
      </div>
    </header>
    <main className="mx-auto max-w-3xl space-y-10 px-4 py-12">
      <PageHeader title={tx("Gizlilik politikası")} description={tx("Bu metin KVKK ve GDPR ilkelerine uygun olarak hazırlanmış bir örnektir; bağlayıcı politika metni değildir.")} />
      <Notice tone="warning" title={tx("Örnek metin")}>{tx("Bu metin bir örnektir ve şirket tarafından gözden geçirilip düzeltilecektir. Hukuki danışmanlık yerine geçmez.")}</Notice>
      <Section plain title={tx("Veri sorumlusu")}>
        <p className="text-sm leading-6">{tx("Şirket unvanı, adresi ve iletişim bilgileri bu alanda duyurulacaktır. Bu bölüm, şirket bilgileri netleştiğinde güncellenecektir.")}</p>
      </Section>
      <Section plain title={tx("Toplanan veriler ve işlenme amaçları")}>
        <ul className="list-disc space-y-2 pl-5 text-sm leading-6">
          <li>{tx("Hesap verileri: kullanıcı adları, adlar ve e-posta adresleri, hesapların oluşturulması ve hizmetin sunulması için işlenir.")}</li>
          <li>{tx("Demo talebi verileri: ad, şirket, e-posta ve mesaj bilgileri, talebinizi yanıtlamak için işlenir.")}</li>
          <li>{tx("Denetim kayıtları: güvenlik ve hizmet izlenebilirliği için işlem kayıtları tutulur.")}</li>
          <li>{tx("Müşteri yedek verileri: yedeklenen dosyalar ve veritabanları, kiracının talimatı doğrultusunda yedekleme ve geri yükleme için işlenir.")}</li>
        </ul>
      </Section>
      <Section plain title={tx("Saklama süreleri")}>
        <ul className="list-disc space-y-2 pl-5 text-sm leading-6">
          <li>{tx("Demo talepleri, silininceye kadar saklanır.")}</li>
          <li>{tx("Silinen hesaplara ait veriler, 30 gün sonra kaldırılır.")}</li>
          <li>{tx("Yedekler, kiracının belirlediği saklama süresine göre tutulur.")}</li>
        </ul>
      </Section>
      <Section plain title={tx("Haklarınız")}>
        <p className="text-sm leading-6">{tx("Kişisel verilerinize erişme, yanlış verilerin düzeltilmesini isteme ve verilerinizin silinmesini talep etme hakkına sahipsiniz. Talepleriniz için aşağıdaki iletişim kanalını kullanabilirsiniz.")}</p>
      </Section>
      <Section plain title={tx("İletişim")}>
        <p className="text-sm leading-6">{tx("İletişim adresi ve e-postası: bu bilgiler şirket bilgileri netleştiğinde buraya yazılacaktır.")}</p>
      </Section>
    </main>
    <footer className="border-t border-border">
      <div className="mx-auto flex max-w-5xl flex-wrap items-center justify-between gap-2 px-4 py-6 text-sm text-muted-foreground">
        <span className="font-semibold text-foreground">{tx("backup-platform")}</span>
        <span>{tx("Tüm hakları saklıdır.")}</span>
      </div>
    </footer>
  </div>
}
