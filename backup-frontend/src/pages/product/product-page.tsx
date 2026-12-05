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
import { Section } from '@/components/ui/section'
import { LanguageSwitcher } from '@/components/layout/language-switcher'
import { PageHeader } from '@/components/ui/page-header'
import { ROUTES } from '@/lib/routes'
import { tx, useLanguage } from '@/lib/i18n'

const PLANS_GB = [1, 2, 5, 20, 50] as const
const FIELDS = ['name', 'company', 'email', 'message']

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
  </div>
}
