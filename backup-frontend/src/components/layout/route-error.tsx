import { PageHeader } from '@/components/ui/page-header'
import { Button } from '@/components/ui/button'
import { tx, useLanguage } from '@/lib/i18n'

export function RouteError() {
  useLanguage()
  return <main className="flex min-h-svh items-center justify-center bg-muted">
    <div role="alert" className="mx-auto max-w-lg space-y-4 p-6 text-center">
      <PageHeader title={tx("Sayfa yüklenemedi.")} />
      <p className="text-muted-foreground">{tx("Beklenmeyen bir hata oluştu. Sayfayı yeniden yükleyin; sürerse destek ekibine bildirin.")}</p>
      <Button onClick={() => window.location.reload()}>{tx("Sayfayı yeniden yükle")}</Button>
    </div>
  </main>
}
