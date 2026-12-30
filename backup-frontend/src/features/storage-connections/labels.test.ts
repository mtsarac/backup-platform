import { describe, expect, it } from 'vitest'
import { ApiError } from '@/lib/api/client'
import { capabilityLabel, connectionHealth, testMessage, configurationSummary, invalidFieldName, isPlatformCreatable, secretStatusLabel, tenantCreateState } from './labels'
import { statusMeta } from '@/lib/status'
import { catalog, fakeProvider, makeConnection } from './test-fixtures'
import { changeLanguage } from '@/lib/i18n/runtime'
import { errorMessage } from '@/lib/api/failure-messages'

describe('tenantCreateState', () => {
  const local = catalog[0]!, central = catalog[1]!, sftp = catalog[2]!, drive = catalog[3]!
  it('refuses Planned, platform-only and over-limit providers and accepts the rest', () => {
    expect(tenantCreateState(sftp, [])).toEqual({ creatable: false, reason: 'Yakında / henüz kullanılamaz' })
    expect(tenantCreateState(drive, []).creatable).toBe(false)
    expect(tenantCreateState(local, []).creatable).toBe(false)
    expect(tenantCreateState(central, []).creatable).toBe(false)
    expect(tenantCreateState(fakeProvider, [])).toEqual({ creatable: true, reason: null })
    const two = [makeConnection({ id: '1', providerType: 'fake-s3' }), makeConnection({ id: '2', providerType: 'fake-s3' })]
    expect(tenantCreateState(fakeProvider, two)).toEqual({ creatable: false, reason: 'Bağlantı sınırına ulaşıldı (2)' })
    expect(tenantCreateState({ ...fakeProvider, maxConnectionsPerTenant: null }, two).creatable).toBe(true)
  })

  it('offers platform creation only for Available platform-creatable providers', () => {
    expect(catalog.filter(isPlatformCreatable).map((provider) => provider.providerType)).toEqual(['central'])
    expect(isPlatformCreatable({ ...catalog[2]!, platformCreatable: true })).toBe(false)
  })
})

describe('presentation helpers', () => {
  it('never maps NotTestable to a success tone', () => {
    expect(statusMeta('connectionTest', 'Succeeded').level).toBe('safe')
    expect(statusMeta('connectionTest', 'NotTestable').level).toBe('neutral')
    expect(statusMeta('connectionTest', 'Failed').level).toBe('urgent')
  })

  it('labels known capabilities and shows unknown ones verbatim', () => {
    expect(capabilityLabel('storage.read')).toBe('Okuma')
    expect(capabilityLabel('storage.atomic-publish')).toBe('Atomik yayımlama')
    expect(capabilityLabel('storage.enumerate')).toBe('Listeleme')
    expect(capabilityLabel('storage.verify-absence')).toBe("Silme doğrulaması")
    expect(capabilityLabel('storage.write')).toBe('storage.write')
    expect(capabilityLabel('storage.teleport')).toBe('storage.teleport')
  })

  it.each(['ok', 'agent_side_storage', 'storage_not_configured', 'provider_not_implemented', 'secret_unavailable', 'secret_undecryptable', 'access_denied', 'folder_is_link', 'invalid_configuration', 'insufficient_space', 'integrity_mismatch', 'not_supported', 'io_error', 'storage_folder_not_found', 'tls_not_offered', 'certificate_untrusted', 'certificate_mismatch', 'tls_session_reuse_required', 'unexpected'])('maps test code %s to Turkish, not the English backend text', (code) => {
    const text = testMessage({ code, message: 'English backend sentence.' })
    expect(text).not.toBe('English backend sentence.')
    expect(text).toMatch(/[ıİşŞğĞüÜöÖçÇ]|\./)
  })

  it('shows reauthorization required for any provider the backend flags, not only Google Drive', () => {
    const flagged = makeConnection({ providerType: 's3', hasSecret: true, configuration: { reauthorizationRequired: 'true' } })
    expect(connectionHealth(flagged)).toEqual({ key: 'reauthorize', label: 'Yeniden yetkilendirme gerekli', level: 'attention' })
  })

  it('explains the operator action for a network-denied storage test in both languages', () => {
    try {
      changeLanguage('tr')
      expect(testMessage({ code: 'network_denied', message: '' })).toContain('platform yöneticisinden izin isteyin')
      changeLanguage('en')
      expect(testMessage({ code: 'network_denied', message: '' })).toContain('Ask the platform operator')
    } finally {
      changeLanguage('tr')
    }
  })

  it('explains a linked folder in both languages instead of calling it a permission error', () => {
    try {
      changeLanguage('tr')
      expect(testMessage({ code: 'folder_is_link', message: '' })).toBe('Klasör bir bağlantı; gerçek klasörü girin.')
      changeLanguage('en')
      expect(testMessage({ code: 'folder_is_link', message: '' })).toBe('The folder is a link; enter the real folder.')
    } finally {
      changeLanguage('tr')
    }
  })

  it('uses a translated fallback rather than the backend message for an unknown or missing code', () => {
    expect(testMessage({ code: 'brand_new', message: 'Something new.' })).toBe('Depolama testinin sonucu belirlenemedi.')
    expect(testMessage({ code: null, message: 'No code.' })).toBe('Depolama testinin sonucu belirlenemedi.')
  })

  it('states the secret presence and never a value', () => {
    expect(secretStatusLabel({ hasSecret: true })).toBe('Kimlik bilgisi kayıtlı')
    expect(secretStatusLabel({ hasSecret: false })).toBe('Yok')
  })

  it('summarises configuration with descriptor labels, falling back to the field name', () => {
    const connection = makeConnection({ configuration: { bucket: 'a', useTls: 'false', port: '', extra: 'x' } })
    expect(configurationSummary(connection, fakeProvider)).toEqual([
      { name: 'bucket', label: "Kova", value: 'a' }, { name: 'useTls', label: 'TLS kullan', value: 'Hayır' }, { name: 'port', label: "Bağlantı noktası", value: '-' }, { name: 'extra', label: 'extra', value: 'x' },
    ])
    expect(configurationSummary(makeConnection())).toEqual([])
  })

  it('labels reauthorizationRequired in Turkish and omits internal 3-2-1 site/mediaClass fields', () => {
    const connection = makeConnection({
      providerType: 'google-drive',
      configuration: { accountEmail: 'owner@example.com', reauthorizationRequired: 'false', site: 'dc-1', mediaClass: 'object-storage' },
    })
    expect(configurationSummary(connection, { configFields: [{ name: 'accountEmail', label: 'Google hesabı', kind: 'Text', required: false, maxLength: 256 }] })).toEqual([
      { name: 'accountEmail', label: 'Google hesabı', value: 'owner@example.com' },
      { name: 'reauthorizationRequired', label: 'Yeniden yetkilendirme gerekli', value: 'Hayır' },
    ])
  })

  it('words concurrent_update for connections, not plans', () => {
    expect(errorMessage(new ApiError(409, { error: 'concurrent_update' }), 'storageConnection')).toMatch(/^Bağlantı başka bir işlemle/)
    expect(errorMessage(new ApiError(409, { error: 'connection_in_use' }), 'storageConnection')).toMatch(/kullanılıyor/)
  })

  it('extracts the invalid configuration or secret field name', () => {
    const error = new ApiError(400, { error: 'invalid_request', field: 'configuration.bucket', code: 'required' })
    expect(invalidFieldName(error, 'configuration')).toBe('bucket')
    expect(invalidFieldName(error, 'secret')).toBeUndefined()
    expect(invalidFieldName(new Error('x'), 'secret')).toBeUndefined()
  })
})
