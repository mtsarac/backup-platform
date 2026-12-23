import { tx, useLanguage } from '@/lib/i18n'
import { Card } from '@/components/ui/card'
import { DesktopNotice } from '@/components/ui/notice'
import { Fact, Facts } from '@/components/ui/section'
import { formatDateTime } from '@/lib/format'
import { QueryState } from '@/components/data/query-state'
import { useAgentSettings } from '@/features/platform/agent-settings/hooks'
import { AgentSettingsForm } from '@/features/platform/agent-settings/agent-settings-form'
import { platformOnlyMessage } from '@/lib/api/failure-messages'

import { useDesktopPage } from '@/hooks/use-large-screen'
export function PlatformAgentSettingsPage() {
  useLanguage()
  const query = useAgentSettings()
  const { large, available } = useDesktopPage()
  return <Card padding="lg">
    <QueryState forbiddenMessage={platformOnlyMessage} isPending={query.isPending} error={query.error}>
      {!large && <div className="space-y-3">
        {query.data && <Facts columns={1}>
          <Fact label={tx('Sunucu HTTPS adresi')}>{query.data.serverUrl ?? '-'}</Fact>
          <Fact label={tx('Kayıt anahtarının geçerlilik süresi (dakika)')}>{String(query.data.enrollmentTokenLifetimeMinutes)}</Fact>
          <Fact label={tx('Son güncelleme')}>{formatDateTime(query.data.updatedAt, tx('Henüz bildirilmedi'))}</Fact>
        </Facts>}
        <DesktopNotice />
      </div>}
      {available && <div hidden={!large}>{query.data && <AgentSettingsForm settings={query.data} />}</div>}
    </QueryState>
  </Card>
}
