import { tx, useLanguage } from '@/lib/i18n'
import { ErrorNotice } from '@/components/ui/notice'
import { SearchablePicker } from '@/components/ui/searchable-picker'
import { useAgents } from '@/features/agents/hooks'
import { FILE_BROWSE_CAPABILITY } from '@/features/file-browsing/types'
import { FolderPicker } from '@/features/file-browsing/folder-picker'
import { useTenant } from '@/features/tenancy/use-tenant'
import { ConfigFieldInputs } from './descriptor-fields'
import type { FieldValues } from './descriptor-values'
import { invalidFieldName } from './labels'
import type { ProviderDescriptor } from './types'

export function LocalTargetFields({ provider, config, error, onConfig }: {
  provider: ProviderDescriptor; config: FieldValues; error: unknown; onConfig: (name: string, value: string) => void
}) {
  useLanguage()
  const { tenantId } = useTenant()
  const agents = useAgents(tenantId)
  const agentId = String(config.agentId ?? '')
  const agent = agents.data?.find(item => item.agentId === agentId)
  const browsable = agent?.capabilities?.some(item => item.identifier === FILE_BROWSE_CAPABILITY && item.support === 'Supported') ?? false
  return <>
    <SearchablePicker label={tx('Bilgisayar')} placeholder={tx('Yedekleme bilgisayarı seçin')} value={agentId}
      options={(agents.data ?? []).map(item => ({ value: item.agentId, label: item.hostName ?? tx('Adsız bilgisayar') }))}
      onChange={value => { onConfig('agentId', value); onConfig('volume', '') }} />
    {agents.error && <ErrorNotice title={tx('Bilgisayar listesi alınamadı')} error={agents.error} onRetry={() => void agents.refetch()} />}
    {agent && (browsable
      ? <FolderPicker key={agentId} agentId={agentId} isWindows={agent.platform?.toLowerCase() === 'windows'} initial={String(config.volume ?? '') || undefined} onPick={path => onConfig('volume', path ?? '')} />
      : <ConfigFieldInputs providerType={provider.providerType} fields={provider.configFields.filter(field => field.name === 'volume')} values={config} invalidName={invalidFieldName(error, 'configuration')} onChange={(name, value) => onConfig(name, String(value))} />)}
  </>
}
