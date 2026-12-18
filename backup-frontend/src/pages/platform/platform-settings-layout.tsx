import { tx, useLanguage } from '@/lib/i18n'
import { Bell, MonitorCog } from 'lucide-react'
import { platformPaths } from '@/features/platform/paths'
import { SettingsLayoutShell } from '@/pages/settings/settings-layout'

export function PlatformSettingsLayout() {
  useLanguage()
  return <SettingsLayoutShell
    title={tx('Platform ayarları')}
    description={tx('Platform genelindeki yönetici ayarlarını yönetin.')}
    navLabel={tx('Platform ayar bölümleri')}
    groups={[{
      label: tx('Ayarlar'),
      items: [
        { to: platformPaths.notificationTransports, label: tx('Bildirim altyapısı'), icon: Bell },
        { to: platformPaths.agentSettings, label: tx('Yedekleme bilgisayarı ayarları'), icon: MonitorCog },
      ],
    }]}
  />
}
