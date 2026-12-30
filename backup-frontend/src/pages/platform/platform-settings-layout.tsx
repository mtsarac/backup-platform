import { tx, useLanguage } from '@/lib/i18n'
import { Bell, KeyRound, MailWarning, MonitorCog } from 'lucide-react'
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
        { to: platformPaths.notificationTransports, label: tx('Bildirimler'), icon: Bell },
        { to: platformPaths.failedDeliveries, label: tx('Başarısız gönderimler'), icon: MailWarning },
        { to: platformPaths.agentSettings, label: tx('Bilgisayar ayarları'), icon: MonitorCog },
        { to: platformPaths.recoveryFile, label: tx('Kurtarma dosyası'), icon: KeyRound },
      ],
    }]}
  />
}
