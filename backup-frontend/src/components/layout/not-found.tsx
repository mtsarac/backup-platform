import { PageHeader } from '@/components/ui/page-header'
import { Link } from 'react-router-dom'
import { linkClass } from '@/components/ui/form-styles'
import { tx, useLanguage } from '@/lib/i18n'

export function NotFound({ standalone = false }: { standalone?: boolean }) {
  useLanguage()
  const content = <div className="mx-auto max-w-lg space-y-3 p-6 text-center">
    <PageHeader title={tx("Sayfa bulunamadı.")} />
    <p className="text-sm text-muted-foreground">{tx("Aradığınız sayfa taşınmış ya da hiç var olmamış olabilir.")}</p>
    <Link className={linkClass} to="/">{tx("Ana sayfaya dön")}</Link>
  </div>
  return standalone ? <main className="flex min-h-svh items-center justify-center bg-muted">{content}</main> : content
}
