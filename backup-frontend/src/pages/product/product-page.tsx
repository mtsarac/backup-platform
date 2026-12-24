import { useRef, useState, type FormEvent } from 'react'
import { Button } from '@/components/ui/button'
import { Field } from '@/components/ui/field'
import { TextArea, TextInput } from '@/components/ui/text-input'
import { ApiError, apiRequest } from '@/lib/api/client'
import { failureMessage } from '@/lib/api/failure-messages'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { Link } from 'react-router-dom'
import { BrandMark } from '@/components/ui/brand-mark'
import { buttonVariants } from '@/components/ui/button-variants'
import { Card } from '@/components/ui/card'
import { Section } from '@/components/ui/section'
import { LanguageSwitcher } from '@/components/layout/language-switcher'
import { ThemeToggle } from '@/components/layout/theme-toggle'
import { PageHeader } from '@/components/ui/page-header'
import { ROUTES } from '@/lib/routes'
import { tx, useLanguage } from '@/lib/i18n'

const PLANS_GB = [1, 2, 5, 20, 50] as const
const FIELDS = ['name', 'company', 'email', 'message']

const FEATURES = [
  [() => tx("Zamanlanmış yedekler"), () => tx("Müşteri bilgisayarlarındaki veritabanlarını ve dosyaları agent ile zamanlanmış olarak yedekleyin.")],
  [() => tx("Depolama seçenekleri"), () => tx("Merkezi depolamayı veya kendi SFTP, S3, Google Drive ya da SMB hedefinizi kullanın.")],
  [() => tx("Şifreli yedekler"), () => tx("Yedekler varsayılan olarak şifrelenir.")],
  [() => tx("Seçtiğiniz hedefe geri yükleme"), () => tx("Bir yedeği istediğiniz hedefe geri yükleyin.")],
  [() => tx("Denetlenen paylaşım"), () => tx("Bir uygulama hata verdiğinde veritabanı yedeğini geliştiricilerle süreli ve denetim kaydıyla paylaşın.")],
  [() => tx("Durum ve hata bildirimleri"), () => tx("Yedek durumunu izleyin ve hatalardan hemen haberdar olun.")],
] as const

const STEPS = [
  [() => tx("Agent'ı kurun"), () => tx("Agent'ı yedeklenecek bilgisayara kurun.")],
  [() => tx("Neyin yedekleneceğini seçin"), () => tx("Veritabanlarını ve klasörleri, zamanlamayı ve hedefi belirleyin.")],
  [() => tx("Yedekler çalışır, geri yüklenebilir"), () => tx("Yedekler zamanlandığı gibi çalışır; gerektiğinde geri yükleyebilirsiniz.")],
] as const

export function ProductPage() {
  useLanguage()
  const formRef = useRef<HTMLFormElement>(null)
  const [state, setState] = useState<'idle' | 'sending' | 'success' | 'error'>('idle')
  const [failure, setFailure] = useState<unknown>()
  const [fieldErrors, setFieldErrors] = useState<Record<string, string>>({})
  const retry = () => formRef.current?.requestSubmit()
  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const form = event.currentTarget
    const data = new FormData(form)
    setState('sending')
    setFieldErrors({})
    try {
      await apiRequest('demo-requests', { method: 'POST', json: Object.fromEntries(data) })
      form.reset()
      setState('success')
    } catch (error) {
      const field = error instanceof ApiError && error.status === 400 ? error.field : undefined
      if (field && FIELDS.includes(field)) {
        setFieldErrors({ [field]: failureMessage(error instanceof ApiError ? error.code : undefined) })
        setState('idle')
        const control = form.elements.namedItem(field)
        if (control instanceof HTMLElement) control.focus()
        return
      }
      setFailure(error)
      setState('error')
    }
  }
  return <div className="min-h-screen bg-background text-foreground">
    <header className="border-b border-border">
      <div className="mx-auto flex max-w-5xl flex-wrap items-center justify-between gap-3 px-4 py-3">
        <BrandMark size="sm" />
        <nav aria-label={tx("Ana gezinme")} className="flex flex-wrap items-center gap-2">
          <LanguageSwitcher />
          <ThemeToggle />
          <Link className={buttonVariants({ variant: 'ghost', className: 'min-h-11' })} to={ROUTES.LOGIN}>{tx("Giriş yap")}</Link>
          <a className={buttonVariants({ className: 'min-h-11' })} href="#demo">{tx("Demo talep et")}</a>
        </nav>
      </div>
    </header>
    <main className="mx-auto max-w-5xl space-y-10 px-4 py-12">
      <PageHeader
        title={tx("Veritabanı yedeklerinizi tek yerden yönetin")}
        description={tx("Bilgisayarlarınızdaki veritabanlarını ve dosyaları düzenli olarak yedekleyin, gerektiğinde geri yükleyin ve her yedeğin durumunu izleyin.")}
        actions={<>
          <Link className={buttonVariants({ variant: 'outline', className: 'min-h-11' })} to={ROUTES.LOGIN}>{tx("Giriş yap")}</Link>
          <a className={buttonVariants({ className: 'min-h-11' })} href="#demo">{tx("Demo talep et")}</a>
        </>}
      />
      <Section plain title={tx("Özellikler")}>
        <ul className="grid gap-6 sm:grid-cols-2 lg:grid-cols-3">
          {FEATURES.map(([title, text]) => <li key={title()} className="space-y-1">
            <h3 className="text-sm font-semibold">{title()}</h3>
            <p className="text-sm text-muted-foreground">{text()}</p>
          </li>)}
        </ul>
      </Section>
      <Section plain title={tx("Nasıl çalışır")}>
        <ol className="grid gap-6 sm:grid-cols-3">
          {STEPS.map(([title, text]) => <li key={title()} className="space-y-1">
            <h3 className="text-sm font-semibold">{title()}</h3>
            <p className="text-sm text-muted-foreground">{text()}</p>
          </li>)}
        </ol>
      </Section>
      <Section plain title={tx("Paketler")} description={tx("Kota, tüm hedefler toplamında sayılır.")}>
        <ul className="grid gap-4 sm:grid-cols-2 lg:grid-cols-5">
          {PLANS_GB.map(gb => <Card as="li" key={gb}>
            <h3 className="text-lg font-semibold">{gb} GB</h3>
            <p className="text-sm text-muted-foreground">{tx("Tüm hedeflerde toplam depolama kotası")}</p>
          </Card>)}
        </ul>
      </Section>
      <div id="demo" className="scroll-mt-6">
        <Section plain title={tx("Demo talebi")}>
          <p className="text-sm text-muted-foreground">{tx("Ürünü denemek için demo talep edebilirsiniz.")}</p>
          <p className="text-sm text-muted-foreground">{tx("Verilerinizin nasıl işlendiğini ")}<Link className="text-primary underline-offset-4 hover:underline" to={ROUTES.PRIVACY}>{tx("Gizlilik politikası")}</Link>{tx(" sayfasından öğrenebilirsiniz.")}</p>
          <form ref={formRef} onSubmit={submit} className="mt-4 max-w-xl space-y-4">
            <Field label={tx('Ad')} error={fieldErrors.name} required>{props => <TextInput {...props} name="name" autoComplete="name" required />}</Field>
            <Field label={tx('Şirket')} error={fieldErrors.company} required>{props => <TextInput {...props} name="company" autoComplete="organization" required />}</Field>
            <Field label={tx('E-posta')} error={fieldErrors.email} required>{props => <TextInput {...props} name="email" type="email" autoComplete="email" required />}</Field>
            <Field label={tx('Mesaj')} error={fieldErrors.message} required>{props => <TextArea {...props} name="message" rows={4} required />}</Field>
            <Button type="submit" disabled={state === 'sending'}>{state === 'sending' ? tx('Gönderiliyor') : tx('Demo talebini gönder')}</Button>
            {state === 'success' && <Notice tone="success">{tx('Demo talebiniz gönderildi.')}</Notice>}
            {state === 'error' && (failure instanceof ApiError
              ? <ErrorNotice error={failure} onRetry={retry} />
              : <ErrorNotice what={tx('Demo talebi gönderilemedi. Lütfen tekrar deneyin.')} actionKind="retry" onRetry={retry} />)}
          </form>
        </Section>
      </div>
    </main>
    <footer className="border-t border-border">
      <div className="mx-auto flex max-w-5xl flex-wrap items-center justify-between gap-2 px-4 py-6 text-sm text-muted-foreground">
        <span className="font-semibold text-foreground">{tx("backup-platform")}</span>
        <Link className={buttonVariants({ variant: 'ghost', className: 'min-h-11' })} to={ROUTES.PRIVACY}>{tx("Gizlilik politikası")}</Link>
        <span>{tx("Tüm hakları saklıdır.")}</span>
      </div>
    </footer>
  </div>
}
