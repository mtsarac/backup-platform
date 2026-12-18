import { screen } from '@testing-library/react'
import { render } from '@/test/render'
import userEvent from '@testing-library/user-event'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import type { JobFormState } from '@/features/backup-jobs/use-job-form'
import { StorageStep } from './storage-step'

vi.mock('@/features/local-disks/add-disk-dialog', () => ({
  AddDiskDialog: ({ agentId, onCreated }: { agentId: string; onCreated: (disk: { id: string }) => void }) =>
    <div data-testid="disk-dialog" data-agent={agentId}><button type="button" onClick={() => onCreated({ id: 'disk-new' })}>diski oluştur</button></div>,
}))
vi.mock('@/features/backup-jobs/storage-connection-dialog', () => ({
  StorageConnectionDialog: ({ providerType, onCreated }: { providerType: string; onCreated: (connection: { id: string; providerType: string }) => void }) =>
    <div data-testid="connection-dialog" data-provider={providerType}><button type="button" onClick={() => onCreated({ id: 'conn-new', providerType })}>bağlantıyı oluştur</button></div>,
}))

const localProvider = {
  providerType: 'local', displayName: 'Yerel disk', availability: 'Available', topology: 'AgentDirect', executionLocation: 'Agent',
  capabilities: [], supportedOwnerships: ['TenantManaged'], tenantCreatable: true, platformCreatable: false, maxConnectionsPerTenant: null,
  configFields: [], secretFields: [], testMode: 'None',
}
const sftpProvider = { ...localProvider, providerType: 'sftp', displayName: 'SFTP', topology: 'BackendRelayed', executionLocation: 'Backend', testMode: 'BackendRoundTrip' }

function makeForm() {
  const setConfiguration = vi.fn()
  const onRefresh = vi.fn()
  const form = {
    values: {
      agentId: 'agent-a',
      configuration: { engine: 'file-system', destinations: [{ storageProvider: 'local', storageConnectionId: null, storageExecutionLocation: 'Agent', isPrimary: true }], requiredVerifiedReplicaCount: 1 },
    },
    errors: {},
    setConfiguration,
    picker: { connections: [], providers: [localProvider, sftpProvider], pending: false, error: null, existingTarget: false, onRefresh },
    agent: { platform: 'Linux' },
    job: undefined,
  } as unknown as JobFormState
  return { form, setConfiguration, onRefresh }
}

function mount(form: JobFormState) {
  const client = new QueryClient()
  return render(<QueryClientProvider client={client}><StorageStep form={form} /></QueryClientProvider>)
}

beforeEach(() => vi.resetAllMocks())

describe('StorageStep destination dialogs', () => {
  it('replaces the primary destination with a local disk created for the selected computer', async () => {
    const { form, setConfiguration, onRefresh } = makeForm()
    mount(form)
    await userEvent.click(screen.getByRole('button', { name: 'Yerel disk ekle' }))
    expect(screen.getByTestId('disk-dialog')).toHaveAttribute('data-agent', 'agent-a')
    await userEvent.click(screen.getByRole('button', { name: 'diski oluştur' }))
    expect(onRefresh).toHaveBeenCalled()
    const configuration = setConfiguration.mock.calls.at(-1)?.[0]
    expect(configuration.destinations).toHaveLength(1)
    expect(configuration.destinations[0]).toMatchObject({ storageProvider: 'local', storageConnectionId: 'disk-new', storageExecutionLocation: 'Agent', isPrimary: true })
  })

  it('opens the connection form in place and closes it once the connection is added', async () => {
    const { form, setConfiguration } = makeForm()
    mount(form)
    await userEvent.click(screen.getByRole('button', { name: 'SFTP ekle' }))
    expect(screen.getByTestId('connection-dialog')).toHaveAttribute('data-provider', 'sftp')
    await userEvent.click(screen.getByRole('button', { name: 'bağlantıyı oluştur' }))
    expect(screen.queryByTestId('connection-dialog')).not.toBeInTheDocument()
    const configuration = setConfiguration.mock.calls.at(-1)?.[0]
    expect(configuration.destinations).toHaveLength(1)
    expect(configuration.destinations[0]).toMatchObject({ storageProvider: 'sftp', storageConnectionId: 'conn-new', storageExecutionLocation: 'Backend', isPrimary: true })
  })

  it('keeps the add buttons disabled for a local disk until a computer is selected', () => {
    const { form } = makeForm()
    form.values.agentId = ''
    mount(form)
    expect(screen.getByRole('button', { name: 'Yerel disk ekle' })).toBeDisabled()
  })
})
