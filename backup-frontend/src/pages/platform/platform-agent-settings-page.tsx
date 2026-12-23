import { useLanguage } from '@/lib/i18n'
import { Card } from '@/components/ui/card'
import { DesktopNotice } from '@/components/ui/notice'
import { QueryState } from '@/components/data/query-state'
import { useAgentSettings } from '@/features/platform/agent-settings/hooks'
import { AgentSettingsForm } from '@/features/platform/agent-settings/agent-settings-form'
import { platformOnlyMessage } from '@/lib/api/failure-messages'

import { useLargeScreen } from '@/hooks/use-large-screen'
export function PlatformAgentSettingsPage() {
  useLanguage()
  const query = useAgentSettings()
  const large = useLargeScreen()
  return <Card padding="lg">
    <QueryState forbiddenMessage={platformOnlyMessage} isPending={query.isPending} error={query.error}>
      {large ? query.data && <AgentSettingsForm settings={query.data} /> : <DesktopNotice />}
    </QueryState>
  </Card>
}
