import { tx, useLanguage } from '@/lib/i18n'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { SearchablePicker } from '@/components/ui/searchable-picker'
import { useAgents } from '@/features/agents/hooks'
import { FILE_BROWSE_CAPABILITY, FILE_BROWSE_CREATE_DIRECTORY_CAPABILITY } from '@/features/file-browsing/types'
import { FolderPicker } from '@/features/file-browsing/folder-picker'
import { useTenant } from '@/features/tenancy/use-tenant'
import type { FieldValues } from './descriptor-values'
import { errorMessage } from '@/lib/api/failure-messages'

export function LocalTargetFields({ config, onConfig }: {
  config: FieldValues; onConfig: (name: string, value: string) => void
}) {
  useLanguage()
  const { tenantId } = useTenant()
  const agents = useAgents(tenantId)
  const agentId = String(config.agentId ?? '')
  const agent = agents.data?.find(item => item.agentId === agentId)
  const offline = agent?.connectivity === 'offline' || agent?.connectivity === 'unknown'
  const browsable = agent?.capabilities?.some(item => item.identifier === FILE_BROWSE_CAPABILITY && item.support === 'Supported') ?? false
  const canCreateFolder = agent?.capabilities?.some(item => item.identifier === FILE_BROWSE_CREATE_DIRECTORY_CAPABILITY && item.support === 'Supported') ?? false
  const currentFolder = String(config.volume ?? '')
  return <>
    <SearchablePicker label={tx('Bilgisayar')} placeholder={tx('Yedekleme bilgisayarı seçin')} value={agentId} disabled={agents.isPending || Boolean(agents.error)}
      error={agents.error ? errorMessage(agents.error) : undefined}
      options={(agents.data ?? []).map(item => ({ value: item.agentId, label: item.hostName ?? tx('Adsız bilgisayar') }))}
      onChange={value => { onConfig('agentId', value); onConfig('volume', '') }} />
    {agents.isPending && <p role="status" className="text-sm text-muted-foreground">{tx('Bilgisayar listesi yükleniyor…')}</p>}
    {agents.error && <ErrorNotice title={tx('Bilgisayar listesi alınamadı')} error={agents.error} onRetry={() => void agents.refetch()} />}
    {!agents.isPending && !agents.error && agents.data?.length === 0 && <Notice tone="info">{tx('Bu çalışma alanında yedekleme bilgisayarı yok.')}</Notice>}
    {agent && (offline
      ? <Notice tone="warning">{tx('Bu yedekleme bilgisayarı çevrimdışı. Disk ve klasör seçmek için bilgisayarı çevrimiçi yapın.')}</Notice>
      : !browsable
        ? <Notice tone="warning">{tx('Bu bilgisayardaki yedekleme programı klasör seçmek için çok eski. Programı güncelleyin.')}</Notice>
        : <FolderPicker key={agentId} agentId={agentId} isWindows={agent.platform?.toLowerCase() === 'windows'} initial={currentFolder || undefined} canCreateFolder={canCreateFolder} requireWritable onPick={path => onConfig('volume', path ?? '')} />)}
    {agent && (offline || !browsable) && currentFolder && <p className="text-sm text-muted-foreground"><code className="min-w-0 break-words">{currentFolder}</code></p>}
  </>
}
