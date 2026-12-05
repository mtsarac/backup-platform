import { tx, useLanguage } from '@/lib/i18n'
import { RouteTabs } from '@/components/ui/tabs'
import { useTenant } from '@/features/tenancy/use-tenant'
import { useLargeScreen } from '@/hooks/use-large-screen'

/** Shared by the computers, discovered-databases and new-computer pages. */
export function AgentsTabs() {
  useLanguage()
  const large = useLargeScreen()
  const { tenantId } = useTenant()
  return <RouteTabs label={tx("Bilgisayar bölümleri")} items={[
    { to: `/tenants/${tenantId}/agents`, label: tx('Bilgisayarlar'), end: true },
    { to: `/tenants/${tenantId}/agents/databases`, label: tx('Bulunan veritabanları') },
    ...(large ? [{ to: `/tenants/${tenantId}/enrollment`, label: tx('Yeni bilgisayar kaydı') }] : []),
  ]} />
}
