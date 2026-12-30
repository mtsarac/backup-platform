import { useLanguage } from '@/lib/i18n'
import { DesktopNotice } from '@/components/ui/notice'
import { useDesktopPage } from '@/hooks/use-large-screen'
import { RecoveryFileForm } from '@/features/platform/recovery-file/recovery-file-form'

export function PlatformRecoveryFilePage() {
  useLanguage()
  const { large, available } = useDesktopPage()
  return <>
    {available && <div hidden={!large}><RecoveryFileForm /></div>}
    {!large && <DesktopNotice />}
  </>
}
