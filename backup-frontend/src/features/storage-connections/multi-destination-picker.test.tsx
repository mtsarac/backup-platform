import { describe, it, expect, vi } from 'vitest'
import { screen, fireEvent, within } from '@testing-library/react'
import { render } from '@/test/render'
import { changeLanguage } from '@/lib/i18n/runtime'
import { MultiDestinationPicker } from './multi-destination-picker'
import type { BackupConfiguration } from '@/features/backup-jobs/types'
import type { ConnectionView, ProviderDescriptor } from './types'

const dummyProviders: ProviderDescriptor[] = [
  {
    providerType: 'local',
    displayName: 'Local (Agent diski)',
    availability: 'Available',
    topology: 'AgentDirect',
    executionLocation: 'Agent',
    capabilities: [],
    supportedOwnerships: ['TenantManaged'],
    tenantCreatable: true,
    platformCreatable: false,
    maxConnectionsPerTenant: 1,
    configFields: [],
    secretFields: [],
    testMode: 'None'
  },
  {
    providerType: 'central',
    displayName: 'Managed Storage (Central)',
    availability: 'Available',
    topology: 'BackendRelayed',
    executionLocation: 'Backend',
    capabilities: [],
    supportedOwnerships: ['PlatformManaged'],
    tenantCreatable: false,
    platformCreatable: true,
    maxConnectionsPerTenant: 1,
    configFields: [],
    secretFields: [],
    testMode: 'None'
  },
  {
    providerType: 'sftp',
    displayName: 'SFTP',
    availability: 'Available',
    topology: 'BackendRelayed',
    executionLocation: 'Backend',
    capabilities: [],
    supportedOwnerships: ['TenantManaged'],
    tenantCreatable: true,
    platformCreatable: false,
    maxConnectionsPerTenant: null,
    configFields: [],
    secretFields: [],
    testMode: 'BackendRoundTrip'
  }
]

const dummyConnections: ConnectionView[] = [
  {
    id: 'conn-local',
    tenantId: 'tenant-1',
    tenantName: null,
    name: 'Default Local',
    providerType: 'local',
    providerDisplayName: 'Local (Agent diski)',
    availability: 'Available',
    ownership: 'TenantManaged',
    quotaScope: 'Default',
    enabled: true,
    administrativelyDisabled: false,
    effectiveEnabled: true,
    isDefault: true,
    capabilities: [],
    configuration: {},
    hasSecret: false,
    secretFieldNames: [],
    secretUpdatedAt: null,
    lastTest: null,
    replicaCount: 0,
    storedBytes: 0,
    createdAt: '',
    updatedAt: '',
    stateChangedAt: null,
    permissions: { canEdit: true, canSetQuotaScope: false, canToggle: true, canDelete: false, canManageSecret: false, canTest: false }
  },
  {
    id: 'conn-sftp-1',
    tenantId: 'tenant-1',
    tenantName: null,
    name: 'Secondary SFTP',
    providerType: 'sftp',
    providerDisplayName: 'SFTP',
    availability: 'Available',
    ownership: 'TenantManaged',
    quotaScope: 'Default',
    enabled: true,
    administrativelyDisabled: false,
    effectiveEnabled: true,
    isDefault: false,
    capabilities: [],
    configuration: {},
    hasSecret: true,
    secretFieldNames: [],
    secretUpdatedAt: null,
    lastTest: null,
    replicaCount: 0,
    storedBytes: 0,
    createdAt: '',
    updatedAt: '',
    stateChangedAt: null,
    permissions: { canEdit: true, canSetQuotaScope: false, canToggle: true, canDelete: true, canManageSecret: true, canTest: true }
  }
]

  it.each([['tr', 'Başka hedef ekle', 'Toplam 1 hedef'], ['en', 'Add another destination', 'Total 1 destinations']] as const)('translates the collapsed replication summary (%s)', (language, title, count) => {
    changeLanguage(language)
    try {
      const configuration = {
        destinations: [{ storageProvider: 'local', storageConnectionId: 'conn-local', storageExecutionLocation: 'Agent', isPrimary: true }],
        requiredVerifiedReplicaCount: 1,
      } as BackupConfiguration
      render(<MultiDestinationPicker configuration={configuration} connections={dummyConnections} providers={dummyProviders} pending={false} error={null} existingTarget={false} onChange={() => {}} onRefresh={() => {}} />)
      const summary = screen.getByText(title, { exact: false }).closest('summary')!
      expect(summary).toHaveTextContent(count)
      expect(summary.parentElement).not.toHaveAttribute('open')
    } finally {
      changeLanguage('tr')
    }
  })

  it.each([false, true])('keeps configured destinations while replication is collapsed (existing target: %s)', existingTarget => {
    const configuration = {
      destinations: [
        { storageProvider: 'local', storageConnectionId: 'conn-local', storageExecutionLocation: 'Agent', isPrimary: true },
        { storageProvider: 'sftp', storageConnectionId: 'conn-sftp-1', storageExecutionLocation: 'Backend', isPrimary: false },
      ],
      requiredVerifiedReplicaCount: 2,
      storagePrefix: 'kept-prefix',
      stagingReference: 'kept-staging',
    } as BackupConfiguration
    const onChange = vi.fn()
    render(<MultiDestinationPicker configuration={configuration} connections={dummyConnections} providers={dummyProviders} pending={false} error={null} existingTarget={existingTarget} onChange={onChange} onRefresh={() => {}} />)
    const summary = screen.getByText('Başka hedef ekle', { exact: false }).closest('summary')!
    expect(summary.parentElement).not.toHaveAttribute('open')
    expect(summary).toHaveTextContent('Toplam 2 hedef')
    expect(screen.getByLabelText('Gerekli doğrulanmış kopya sayısı')).not.toBeVisible()
    fireEvent.click(summary)
    expect(screen.getByRole('spinbutton', { name: 'Gerekli doğrulanmış kopya sayısı' })).toHaveValue(2)
    fireEvent.change(screen.getByLabelText('Depolama sağlayıcısı'), { target: { value: 'central' } })
    expect(onChange.mock.lastCall?.[0]).toMatchObject({
      destinations: [{ ...configuration.destinations[0], storageProvider: 'central', storageConnectionId: null, storageExecutionLocation: 'Backend' }, configuration.destinations[1]],
      requiredVerifiedReplicaCount: 2,
      storagePrefix: 'kept-prefix',
      stagingReference: 'kept-staging',
    })
  })

  it.each([{ replicaError: 'Invalid replica count' }, { replicationError: 'Invalid source site' }, { fieldError: 'Invalid destination' }])('opens replication for validation errors', errors => {
    const configuration = {
      destinations: [{ storageProvider: 'local', storageConnectionId: 'conn-local', storageExecutionLocation: 'Agent', isPrimary: true }],
      requiredVerifiedReplicaCount: 1,
    } as BackupConfiguration
    render(<MultiDestinationPicker configuration={configuration} connections={dummyConnections} providers={dummyProviders} pending={false} error={null} existingTarget={false} onChange={() => {}} onRefresh={() => {}} {...errors} />)
    expect(screen.getByText('Başka hedef ekle', { exact: false }).closest('details')).toHaveAttribute('open')
    expect(screen.getByRole('alert')).toHaveTextContent(Object.values(errors)[0])
  })

describe('MultiDestinationPicker', () => {
  it.each([
    ['tr', 'Çalışma alanı yönetimli', 'Platform yönetimli'],
    ['en', 'Workspace-managed', 'Platform-managed'],
  ] as const)('shows only platform ownership in job storage labels (%s)', (language, tenantLabel, platformLabel) => {
    changeLanguage(language)
    try {
      const managed = { ...dummyConnections[0]!, id: 'conn-central', name: 'Managed', providerType: 'central', providerDisplayName: 'Managed Storage (Central)', ownership: 'PlatformManaged' as const }
      const connections = [...dummyConnections, managed]
      const configuration = {
        engine: 'mssql', database: 'TestDB', host: 'localhost', port: null,
        integratedSecurity: true, databaseCredentialReference: null,
        encrypt: true, trustServerCertificate: false, stagingReference: 'default',
        storagePrefix: '', copyOnly: true, checksumPolicy: 'Required', compressionPolicy: 'Preferred',
        destinations: [
          { storageProvider: 'local', storageConnectionId: 'conn-local', storageExecutionLocation: 'Agent', isPrimary: true },
          { storageProvider: 'central', storageConnectionId: 'conn-central', storageExecutionLocation: 'Backend', isPrimary: false },
        ],
        requiredVerifiedReplicaCount: 1,
      } as BackupConfiguration
      const props = { connections, providers: dummyProviders, pending: false, error: null, existingTarget: true, onChange: () => {}, onRefresh: () => {} }
      const { container, rerender } = render(<MultiDestinationPicker {...props} configuration={configuration} />)
      const options = () => [...container.querySelectorAll<HTMLOptionElement>('#primary-storage-connection option')].map(option => option.textContent ?? '')
      expect(options()).toHaveLength(1)
      expect(options().every(label => !label.includes(tenantLabel))).toBe(true)
      expect(container.textContent).toContain(`Managed (${platformLabel})`)
      rerender(<MultiDestinationPicker {...props} configuration={{ ...configuration, destinations: configuration.destinations.map(destination => ({ ...destination, isPrimary: !destination.isPrimary })) }} />)
      expect(options().every(label => label.includes(platformLabel))).toBe(true)
      expect(container.textContent).not.toContain(tenantLabel)
      expect(container.textContent).not.toContain('Default Local ()')
    } finally {
      changeLanguage('tr')
    }
  })

  it('renders a canonical API response whose primary is not the first destination', () => {
    const configuration = {
      engine: 'mssql', database: 'TestDB', host: 'localhost', port: null,
      integratedSecurity: true, databaseCredentialReference: null,
      encrypt: true, trustServerCertificate: false, stagingReference: 'default',
      storagePrefix: '', copyOnly: true, checksumPolicy: 'Required', compressionPolicy: 'Preferred',
      destinations: [
        { storageProvider: 'local', storageConnectionId: 'conn-local', storageExecutionLocation: 'Agent', isPrimary: false },
        { storageProvider: 'sftp', storageConnectionId: 'conn-sftp-1', storageExecutionLocation: 'Backend', isPrimary: true },
      ],
      requiredVerifiedReplicaCount: 1,
    } as BackupConfiguration
    const onChange = vi.fn()
    render(<MultiDestinationPicker configuration={configuration} connections={dummyConnections} providers={dummyProviders} pending={false} error={null} existingTarget={true} onChange={onChange} onRefresh={() => {}} />)
    expect(screen.getByLabelText("Depolama sağlayıcısı")).toHaveValue('sftp')
    expect(screen.getByLabelText('Depolama bağlantısı')).toHaveValue('conn-sftp-1')
    fireEvent.change(screen.getByLabelText("Depolama sağlayıcısı"), { target: { value: 'local' } })
    expect(onChange.mock.calls[0]![0]!.destinations[0]).toEqual(configuration.destinations![0])
    expect(onChange.mock.calls[0]![0]!.destinations[1]).toMatchObject({ storageProvider: 'local', storageConnectionId: null, isPrimary: true })
    expect(onChange.mock.calls[0]![0]!).not.toHaveProperty('storageProvider')
  })

  it('lists only the connections of the selected provider and shows translated provider names', () => {
    const configuration = {
      engine: 'mssql', database: 'TestDB', host: 'localhost', port: null,
      integratedSecurity: true, databaseCredentialReference: null,
      encrypt: true, trustServerCertificate: false, stagingReference: 'default',
      storagePrefix: '', copyOnly: true, checksumPolicy: 'Required', compressionPolicy: 'Preferred',
      destinations: [{ storageProvider: 'local', storageConnectionId: 'conn-local', storageExecutionLocation: 'Agent', isPrimary: true }],
      requiredVerifiedReplicaCount: 1,
    } as BackupConfiguration
    render(<MultiDestinationPicker configuration={configuration} connections={dummyConnections} providers={dummyProviders} pending={false} error={null} existingTarget={true} onChange={() => {}} onRefresh={() => {}} />)
    const connection = screen.getByLabelText('Depolama bağlantısı')
    expect(within(connection).getAllByRole('option').map(option => option.getAttribute('value'))).toEqual([''])
    expect(within(screen.getByLabelText('Depolama sağlayıcısı')).getByRole('option', { name: 'Yerel yedekleme bilgisayarı diski' })).toBeInTheDocument()
    expect(within(connection).getByRole('option', { name: 'Default Local · Kullanılabilir' })).toBeInTheDocument()
  })

  it('renders primary destination and allows adding a second destination', () => {
    const config: BackupConfiguration = {
      engine: 'mssql', database: 'TestDB', host: 'localhost', port: null,
      integratedSecurity: true, databaseCredentialReference: null,
      encrypt: true, trustServerCertificate: false, stagingReference: 'default',
      storagePrefix: '', copyOnly: true,
      checksumPolicy: 'Required', compressionPolicy: 'Preferred', encryptionPolicy: 'Off',
      destinations: [
        { storageProvider: 'local', storageConnectionId: 'conn-local', storageExecutionLocation: 'Agent', isPrimary: true }
      ],
      requiredVerifiedReplicaCount: 1
    }

    const onChange = vi.fn()
    render(
      <MultiDestinationPicker
        configuration={config}
        connections={dummyConnections}
        providers={dummyProviders}
        pending={false}
        error={null}
        existingTarget={true}
        onChange={onChange}
        onRefresh={() => {}}
      />
    )

    fireEvent.click(screen.getByText('Başka hedef ekle', { exact: false }))
    expect(screen.getByText("Birincil")).toBeInTheDocument()
    expect(screen.getByText(/Toplam 1 hedef/)).toBeInTheDocument()

    const select = screen.getByLabelText("Yeni çoğaltma hedefi ekle")
    fireEvent.change(select, { target: { value: 'conn-sftp-1' } })

    expect(onChange).toHaveBeenCalled()
    const updated = onChange.mock.calls[0]![0]! as BackupConfiguration
    expect(updated.destinations).toHaveLength(2)
    expect(updated.destinations[1]).toMatchObject({
      storageProvider: 'sftp',
      storageConnectionId: 'conn-sftp-1',
      storageExecutionLocation: 'Backend',
      isPrimary: false
    })
  })

  it('allows changing primary destination and removing a destination', () => {
    const config: BackupConfiguration = {
      engine: 'mssql', database: 'TestDB', host: 'localhost', port: null,
      integratedSecurity: true, databaseCredentialReference: null,
      encrypt: true, trustServerCertificate: false, stagingReference: 'default',
      storagePrefix: '', copyOnly: true,
      checksumPolicy: 'Required', compressionPolicy: 'Preferred', encryptionPolicy: 'Off',
      destinations: [
        { storageProvider: 'local', storageConnectionId: 'conn-local', storageExecutionLocation: 'Agent', isPrimary: true },
        { storageProvider: 'sftp', storageConnectionId: 'conn-sftp-1', storageExecutionLocation: 'Backend', isPrimary: false }
      ],
      requiredVerifiedReplicaCount: 2
    }

    const onChange = vi.fn()
    render(
      <MultiDestinationPicker
        configuration={config}
        connections={dummyConnections}
        providers={dummyProviders}
        pending={false}
        error={null}
        existingTarget={true}
        onChange={onChange}
        onRefresh={() => {}}
      />
    )

    fireEvent.click(screen.getByText('Başka hedef ekle', { exact: false }))
    expect(screen.getByText(/Toplam 2 hedef/)).toBeInTheDocument()
    const count = screen.getByRole('spinbutton', { name: 'Gerekli doğrulanmış kopya sayısı' })
    expect(count).toHaveAttribute('min', '1')
    expect(count).toHaveAttribute('max', '2')
    fireEvent.change(count, { target: { value: '0' } })
    expect(onChange.mock.lastCall?.[0].requiredVerifiedReplicaCount).toBe(1)
    fireEvent.change(count, { target: { value: '9' } })
    expect(onChange.mock.lastCall?.[0].requiredVerifiedReplicaCount).toBe(2)
    onChange.mockClear()

    const makePrimaryBtn = screen.getByRole('button', { name: "Birincil yap" })
    fireEvent.click(makePrimaryBtn)

    expect(onChange).toHaveBeenCalled()
    const updatedPrimary = onChange.mock.calls[0]![0]! as BackupConfiguration
    expect(updatedPrimary.destinations.find(d => d.isPrimary)).toMatchObject({ storageProvider: 'sftp', storageConnectionId: 'conn-sftp-1' })
    expect(updatedPrimary.destinations[1]!.isPrimary).toBe(true)
    expect(updatedPrimary.destinations[0]!.isPrimary).toBe(false)

    const removeBtn = screen.getByRole('button', { name: /Kaldır - SFTP/i })
    fireEvent.click(removeBtn)

    const updatedRemoved = onChange.mock.calls[1]![0]! as BackupConfiguration
    expect(updatedRemoved.destinations).toHaveLength(1)
    expect(updatedRemoved.requiredVerifiedReplicaCount).toBe(1)

    fireEvent.click(screen.getByRole('button', { name: /Kaldır - Yerel yedekleme bilgisayarı diski/i }))
    const withoutPrimary = onChange.mock.calls[2]![0]! as BackupConfiguration
    expect(withoutPrimary.destinations).toEqual([{ ...config.destinations[1], isPrimary: true }])
  })

  it('edits the primary destination in place and leaves replicas untouched', () => {
    const config: BackupConfiguration = {
      engine: 'mssql', database: 'TestDB', host: 'localhost', port: null,
      integratedSecurity: true, databaseCredentialReference: null,
      encrypt: true, trustServerCertificate: false, stagingReference: 'default',
      storagePrefix: '', copyOnly: true,
      checksumPolicy: 'Required', compressionPolicy: 'Preferred', encryptionPolicy: 'Off',
      destinations: [
        { storageProvider: 'local', storageConnectionId: 'conn-local', storageExecutionLocation: 'Agent', isPrimary: false },
        { storageProvider: 'sftp', storageConnectionId: 'conn-sftp-1', storageExecutionLocation: 'Backend', isPrimary: true }
      ],
      requiredVerifiedReplicaCount: 2
    }
    const onChange = vi.fn()
    render(<MultiDestinationPicker configuration={config} connections={dummyConnections} providers={dummyProviders} pending={false} error={null} existingTarget={true} onChange={onChange} onRefresh={() => {}} />)

    expect(screen.getByLabelText('Depolama bağlantısı')).toHaveValue('conn-sftp-1')
    fireEvent.change(screen.getByLabelText("Depolama sağlayıcısı"), { target: { value: 'central' } })

    const updated = onChange.mock.calls[0]![0]! as BackupConfiguration
    expect(updated.destinations).toEqual([
      config.destinations[0],
      { storageProvider: 'central', storageConnectionId: null, storageExecutionLocation: 'Backend', isPrimary: true }
    ])
  })

  it('shows execution guard warning when >1 destination is configured', () => {
    const config: BackupConfiguration = {
      engine: 'mssql', database: 'TestDB', host: 'localhost', port: null,
      integratedSecurity: true, databaseCredentialReference: null,
      encrypt: true, trustServerCertificate: false, stagingReference: 'default',
      storagePrefix: '', copyOnly: true,
      checksumPolicy: 'Required', compressionPolicy: 'Preferred', encryptionPolicy: 'Off',
      destinations: [
        { storageProvider: 'local', storageConnectionId: 'conn-local', storageExecutionLocation: 'Agent', isPrimary: true },
        { storageProvider: 'sftp', storageConnectionId: 'conn-sftp-1', storageExecutionLocation: 'Backend', isPrimary: false }
      ],
      requiredVerifiedReplicaCount: 2
    }

    render(
      <MultiDestinationPicker
        configuration={config}
        connections={dummyConnections}
        providers={dummyProviders}
        pending={false}
        error={null}
        existingTarget={true}
        onChange={() => {}}
        onRefresh={() => {}}
      />
    )

    expect(screen.getByText(/(?:Each destination is written and verified independently|Her hedefe ayrı yazılır ve bağımsız olarak doğrulanır)/i)).toBeInTheDocument()
  })
  it('keeps default and explicit destinations distinct in compact edit mode', () => {
    const config = {
      destinations: [
        { storageProvider: 'sftp', storageConnectionId: 'conn-sftp-1', storageExecutionLocation: 'Backend', isPrimary: false },
        { storageProvider: 'local', storageConnectionId: 'conn-local', storageExecutionLocation: 'Agent', isPrimary: true },
      ],
      requiredVerifiedReplicaCount: 2,
    } as BackupConfiguration
    const onChange = vi.fn()
    const props = { connections: dummyConnections, providers: dummyProviders, pending: false, error: null, existingTarget: true, compact: true, onChange, onRefresh: () => {} }
    const { rerender } = render(<MultiDestinationPicker {...props} configuration={config} />)
    const destination = screen.getByLabelText('Depolama hedefi')
    expect(destination).toHaveValue(JSON.stringify(['local', null]))
    const defaults = within(destination).getAllByRole('option').filter(option => (option as HTMLOptionElement).value.endsWith(',null]'))
    expect(new Set(defaults.map(option => option.textContent)).size).toBe(dummyProviders.length)
    expect(defaults.find(option => (option as HTMLOptionElement).value === JSON.stringify(['sftp', null]))).toHaveTextContent('SFTP')
    fireEvent.change(destination, { target: { value: JSON.stringify(['local', null]) } })
    expect(onChange.mock.calls[0]![0]!.destinations).toEqual([config.destinations[0], { ...config.destinations[1], storageConnectionId: null }])
    fireEvent.change(destination, { target: { value: JSON.stringify(['central', null]) } })
    expect(onChange.mock.calls[1]![0]!.destinations).toEqual([config.destinations[0], { storageProvider: 'central', storageConnectionId: null, storageExecutionLocation: 'Backend', isPrimary: true }])
    rerender(<MultiDestinationPicker {...props} configuration={{ ...config, destinations: [config.destinations[0]!, { ...config.destinations[1]!, storageConnectionId: null }] }} />)
    expect(screen.getByLabelText('Depolama hedefi')).toHaveValue(JSON.stringify(['local', null]))
  })

  it('preserves a missing saved destination in compact edit mode', () => {
    const config = {
      destinations: [{ storageProvider: 'missing-provider', storageConnectionId: 'missing-id', storageExecutionLocation: 'Agent', isPrimary: true }],
      requiredVerifiedReplicaCount: 1,
    } as BackupConfiguration
    const onChange = vi.fn()
    render(<MultiDestinationPicker configuration={config} connections={dummyConnections} providers={dummyProviders} pending={false} error={null} existingTarget compact onChange={onChange} onRefresh={() => {}} />)
    const destination = screen.getByLabelText('Depolama hedefi')
    expect(destination).toHaveValue(JSON.stringify(['missing-provider', 'missing-id']))
    expect(within(destination).getByRole('option', { name: /missing-id/ })).toBeDisabled()
    expect(onChange).not.toHaveBeenCalled()
  })

  it('shows platform ownership and retains an unavailable saved connection in compact mode', () => {
    const connection = { ...dummyConnections[0]!, id: 'managed', name: 'Managed', providerType: 'central', providerDisplayName: 'Managed Storage (Central)', ownership: 'PlatformManaged', effectiveEnabled: false } as ConnectionView
    const config = {
      destinations: [{ storageProvider: 'central', storageConnectionId: 'managed', storageExecutionLocation: 'Backend', isPrimary: true }],
      requiredVerifiedReplicaCount: 1,
    } as BackupConfiguration
    const onChange = vi.fn()
    render(<MultiDestinationPicker configuration={config} connections={[connection]} providers={dummyProviders} pending={false} error={null} existingTarget compact onChange={onChange} onRefresh={() => {}} />)
    const destination = screen.getByLabelText('Depolama hedefi')
    expect(destination).toHaveValue(JSON.stringify(['central', null]))
    expect(within(destination).getByRole('option', { name: 'Managed · Platform yönetimli · Devre dışı' })).toBeDisabled()
    expect(onChange).not.toHaveBeenCalled()
  })

  it('lists the central default once in the compact picker and in the replication select', () => {
    const central = { ...dummyConnections[0]!, id: 'conn-central', name: 'Managed Storage', providerType: 'central', providerDisplayName: 'Managed Storage (Central)', ownership: 'PlatformManaged', isDefault: true } as ConnectionView
    const config = {
      destinations: [{ storageProvider: 'local', storageConnectionId: null, storageExecutionLocation: 'Agent', isPrimary: true }],
      requiredVerifiedReplicaCount: 1,
    } as BackupConfiguration
    render(<MultiDestinationPicker configuration={config} connections={[dummyConnections[0]!, central]} providers={dummyProviders} pending={false} error={null} existingTarget={false} compact onChange={() => {}} onRefresh={() => {}} />)
    const names = (select: HTMLElement) => within(select).getAllByRole('option').map(option => option.textContent)
    expect(names(screen.getByLabelText('Depolama hedefi')).filter(text => text?.includes('Merkezi depolama'))).toEqual(['Merkezi depolama · Platform yönetimli · Kullanılabilir'])
    expect(names(screen.getByLabelText('Yeni çoğaltma hedefi ekle')).filter(text => text?.includes('Merkezi depolama')).map(text => text?.trim())).toEqual(['Merkezi depolama'])
  })

  it('lists the central default once in the wizard connection select', () => {
    const central = { ...dummyConnections[0]!, id: 'conn-central', name: 'Managed Storage', providerType: 'central', providerDisplayName: 'Managed Storage (Central)', ownership: 'PlatformManaged', isDefault: true } as ConnectionView
    const config = {
      destinations: [{ storageProvider: 'central', storageConnectionId: null, storageExecutionLocation: 'Backend', isPrimary: true }],
      requiredVerifiedReplicaCount: 1,
    } as BackupConfiguration
    render(<MultiDestinationPicker configuration={config} connections={[dummyConnections[0]!, central]} providers={dummyProviders} pending={false} error={null} existingTarget={false} onChange={() => {}} onRefresh={() => {}} />)
    expect(within(screen.getByLabelText('Depolama bağlantısı')).getAllByRole('option').map(option => option.textContent)).toEqual(['Merkezi depolama · Platform yönetimli · Kullanılabilir'])
  })
  it('shows only the connection name in the searchable field and keeps provider and status in the options', async () => {
    const config = {
      destinations: [{ storageProvider: 'sftp', storageConnectionId: 'conn-sftp-1', storageExecutionLocation: 'Backend', isPrimary: true }],
      requiredVerifiedReplicaCount: 1,
    } as BackupConfiguration
    render(<MultiDestinationPicker configuration={config} connections={dummyConnections} providers={dummyProviders} pending={false} error={null} existingTarget onChange={() => {}} onRefresh={() => {}} searchable />)
    const field = screen.getByLabelText('Depolama bağlantısı')
    expect(field).toHaveValue('Secondary SFTP')
    fireEvent.click(field)
    const option = await within(document.getElementById(`${field.id}-list`)!).findByRole('option', { name: /Secondary SFTP/ })
    expect(option).toHaveTextContent('SFTP')
    expect(option).toHaveTextContent('Kullanılabilir')
  })
})
