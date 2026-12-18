import { useLanguage } from '@/lib/i18n'
import { Card } from '@/components/ui/card'
import { QueryState } from '@/components/data/query-state'
import { useAgentSettings } from '@/features/platform/agent-settings/hooks'
import { AgentSettingsForm } from '@/features/platform/agent-settings/agent-settings-form'
import { platformOnlyMessage } from '@/lib/api/failure-messages'

export function PlatformAgentSettingsPage() {
  useLanguage()
  const query = useAgentSettings()
  return <Card padding="lg">
    <QueryState forbiddenMessage={platformOnlyMessage} isPending={query.isPending} error={query.error}>
      {query.data && <AgentSettingsForm settings={query.data} />}
    </QueryState>
  </Card>
}
