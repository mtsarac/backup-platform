import { catalog, makeConnection, makeProvider } from '@/features/storage-connections/test-fixtures'
import type { ConnectionView, ProviderDescriptor } from '@/features/storage-connections/types'

const text = (name: string, label: string, required = true, maxLength = 512) => ({ name, label, kind: 'Text' as const, required, maxLength })

export const dialogCatalog: ProviderDescriptor[] = [
  ...catalog.filter(item => item.providerType === 'local' || item.providerType === 'central' || item.providerType === 'google-drive'),
  makeProvider({
    providerType: 'sftp', displayName: 'SFTP', availability: 'Available', topology: 'AgentDirect', executionLocation: 'Backend',
    tenantCreatable: true, testMode: 'AgentSide', capabilities: ['storage.read', 'storage.delete'],
    configFields: [
      text('host', 'Host', true, 253), text('port', 'Port', false, 5), text('username', 'Username', true, 128),
      text('authenticationType', 'Authentication type', true, 16), text('remoteBaseDirectory', 'Remote base directory', false, 512),
      text('hostKeyFingerprint', 'SSH host key fingerprint (SHA256)', true, 64),
    ],
    secretFields: [{ name: 'password', label: 'Password', required: false }],
  }),
  makeProvider({
    providerType: 's3', displayName: 'S3-compatible object storage', availability: 'Available', topology: 'AgentDirect', executionLocation: 'Backend',
    tenantCreatable: true, testMode: 'BackendReadAccess', capabilities: ['storage.read', 'storage.delete'],
    configFields: [text('endpoint', 'HTTPS endpoint'), text('bucket', 'Bucket', true, 63), text('region', 'Signing region', true, 64)],
    secretFields: [{ name: 'accessKey', label: 'Access key', required: true }, { name: 'secretKey', label: 'Secret key', required: true }],
  }),
]

export const dialogConnection = (providerType: 'sftp' | 's3') => makeConnection({
  id: `conn-${providerType}`, name: `${providerType.toUpperCase()} destination`, providerType,
  providerDisplayName: providerType === 'sftp' ? 'SFTP' : 'S3-compatible object storage', isDefault: false, hasSecret: true,
})

export const passedTest = (connection: ConnectionView) => ({
  connection, test: { status: 'Succeeded' as const, code: 'ok', message: '', testedAt: '2026-10-06T10:00:00Z', durationMs: 12 },
})
