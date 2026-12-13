import { Outlet } from 'react-router-dom'
import { RouteTabs } from '@/components/ui/tabs'
import { tx, useLanguage } from '@/lib/i18n'

export function AccountTabs() {
  useLanguage()
  return <RouteTabs label={tx("Hesap ayarları")} items={[
    { to: '/account', label: tx('Hesap'), end: true },
    { to: '/account/sessions', label: tx('Oturumlarım') },
    { to: '/account/security', label: tx('Güvenlik') },
    { to: '/account/passkeys', label: tx('Geçiş anahtarları') },
  ]} />
}

export function AccountLayout() {
  return <div className="max-w-3xl space-y-6">
    <Outlet />
  </div>
}
