import { currentLocale, tx } from '@/lib/i18n'
import type { StatusLevel } from '@/lib/status'
import { ApiError } from '@/lib/api/client'
import type { TechnicalItem } from '@/components/ui/technical-details'
import { formatBytes } from '@/lib/format'
import type {
  ConfigurationValue, ConnectionTest, ConnectionView, ExecutionLocation, ProviderDescriptor, ProviderTopology, TestMode,
  
} from './types'

const capabilityLabels: Record<string, string> = {
  get 'storage.read'() { return tx("Okuma") },
  get 'storage.delete'() { return tx("Silme") },
  get 'storage.atomic-publish'() { return tx("Atomik yayımlama") },
  get 'storage.enumerate'() { return tx("Listeleme") },
  get 'storage.verify-absence'() { return tx("Silme doğrulama") },
  get 'storage.server-side-checksum'() { return tx("Sunucu tarafı checksum") },
  get 'storage.capacity-query'() { return tx("Kapasite sorgusu") },
  get 'storage.resume'() { return tx("Kaldığı yerden devam") },
  get 'storage.multipart'() { return tx("Çok parçalı yükleme") },
  get 'storage.immutable'() { return tx("Değişmezlik (immutable)") },
}

const testMessages: Record<string, string> = {
  get ok() { return tx("Yazma, doğrulama ve silme sınaması başarılı.") },
  get access_verified() { return tx("Bucket erişimi ve Object Lock ayarları doğrulandı. Yazılan her yedek ayrıca okunarak doğrulanır.") },
  get agent_side_storage() { return tx("Backend Agent diskine erişemez; bu hedef backup çalışırken Agent tarafından denetlenir.") },
  get storage_not_configured() { return tx("Depolama yapılandırılmamış.") },
  get provider_not_implemented() { return tx("Bu Storage Provider henüz uygulanmadı; test edilemez.") },
  get secret_unavailable() { return tx("Kimlik bilgisi kullanılamıyor; kimlik bilgisini yeniden ayarlayın.") },
  get access_denied() { return tx("Depolama erişim izni reddedildi.") },
  get invalid_configuration() { return tx("Depolama yapılandırması geçersiz.") },
  get insufficient_space() { return tx("Depolamada yeterli boş alan yok.") },
  get integrity_mismatch() { return tx("Yazılan veri doğrulanamadı (checksum uyuşmuyor).") },
  get not_supported() { return tx("Depolama bu işlemi desteklemiyor.") },
  get io_error() { return tx("Depolama dosya işlemi tamamlanamadı.") },
  get unexpected() { return tx("Test beklenmeyen bir nedenle tamamlanamadı.") },
  get host_key_mismatch() { return tx("SFTP sunucu anahtarı parmak izi uyuşmuyor. Güvenilir kanaldan doğrulamadan değiştirmeyin.") },
  get authentication_failed() { return tx("SFTP kimlik doğrulaması başarısız. Kullanıcı ve yeni kimlik bilgisini kontrol edin.") },
  get timeout() { return tx("Depolama bağlantısı zaman aşımına uğradı.") },
  get network_denied() { return tx("Depolama sunucusuna erişim ağ güvenlik politikası tarafından engellendi. Özel ağ için platform yöneticisinden izin isteyin.") },
  get network_unavailable() { return tx("Depolama sunucusuna ağ üzerinden ulaşılamıyor.") },
}

/** Test results use stable codes; unknown backend messages must not leak into the primary text. */
export function testMessage(test: Pick<ConnectionTest, 'code' | 'message'>): string {
  return test.code && Object.hasOwn(testMessages, test.code) ? testMessages[test.code] : tx('Unknown storage test result.')
}

export function testTechnical(test: Pick<ConnectionTest, 'code' | 'message'>): TechnicalItem[] {
  return [
    ...(test.code ? [{ label: tx('Hata kodu'), value: test.code }] : []),
    ...(test.message ? [{ label: tx('Sunucu mesajı'), value: test.message }] : []),
  ]
}

/** Known capability identifiers get a Turkish word; anything else is shown by its raw identifier so nothing is hidden. */
export function capabilityLabel(capability: string): string {
  return Object.hasOwn(capabilityLabels, capability) ? capabilityLabels[capability] : capability
}

/** The two system defaults are stored as "Local" and "Managed Storage"; users see plain names. A default the user renamed keeps its own name. */
export function connectionDisplayName(connection: Pick<ConnectionView, 'name' | 'providerType' | 'isDefault'>): string {
  if (connection.isDefault && connection.providerType === 'local' && connection.name === 'Local') return tx('Yerel disk')
  if (connection.isDefault && connection.providerType === 'central' && connection.name === 'Managed Storage') return tx('Merkezi depolama')
  return connection.name
}

/** The backend marks one default per provider type; the one users care about is the local disk, used when no connection is chosen. */
export const showsDefaultBadge = (connection: Pick<ConnectionView, 'providerType' | 'isDefault'>) => connection.isDefault && connection.providerType === 'local'

export type Health = { key: 'disabled' | 'reauthorize' | 'failed' | 'untested' | 'platform-tested' | 'agent-side' | 'healthy'; label: string; level: StatusLevel }

/**
 * One at-a-glance state for a destination, strongest problem first. It only restates what the API reported (enablement, the last test,
 * the Google re-authorization flag): a destination is never called healthy without a successful test.
 */
export function connectionHealth(connection: Pick<ConnectionView, 'effectiveEnabled' | 'lastTest' | 'providerType' | 'hasSecret' | 'configuration' | 'ownership' | 'permissions'>): Health {
  if (!connection.effectiveEnabled) return { key: 'disabled', label: tx('Devre dışı'), level: 'attention' }
  if (connection.providerType === 'google-drive' && (!connection.hasSecret || connection.configuration?.reauthorizationRequired === 'true')) return { key: 'reauthorize', label: connection.configuration?.reauthorizationRequired === 'true' ? tx('Yeniden yetkilendirme gerekli') : tx('Yetkilendirme gerekiyor'), level: 'attention' }
  const test = connection.lastTest
  // A platform-managed destination the tenant cannot test is tested by the platform: "Test edilmedi" would read as a gap the tenant has to close.
  if (!test) return connection.ownership === 'PlatformManaged' && !connection.permissions.canTest ? { key: 'platform-tested', label: tx('Test platform tarafından yapılır'), level: 'neutral' } : { key: 'untested', label: tx('Test edilmedi'), level: 'neutral' }
  if (test.status === 'Failed') return { key: 'failed', label: tx('Bağlantı sorunu'), level: 'urgent' }
  if (test.status === 'NotTestable') return { key: 'agent-side', label: tx('Test yedekleme bilgisayarında yapılır'), level: 'neutral' }
  return { key: 'healthy', label: tx('Sağlıklı'), level: 'safe' }
}

const topologyLabels: Record<ProviderTopology, string> = { get AgentDirect() { return tx("Agent doğrudan yazar") }, get BackendRelayed() { return tx("Backend üzerinden aktarılır") } }
const executionLocationLabels: Record<ExecutionLocation, string> = { get Agent() { return tx("Agent") }, get Backend() { return tx("Backend") } }
const testModeLabels: Record<TestMode, string> = {
  get BackendRoundTrip() { return tx("Backend yazma / doğrulama / silme sınaması") },
  get BackendReadAccess() { return tx("Bucket erişimi ve koruma ayarları; WORM sınama nesnesi oluşturulmaz") },
  get AgentSide() { return tx("Agent tarafında; backend erişemez, sonuç Test edilemez olur") },
  get None() { return tx("Test desteklenmiyor") },
}

export function topologyLabel(topology: ProviderTopology | null) {
  return topology ? topologyLabels[topology] : '—'
}

export function executionLocationLabel(location: ExecutionLocation | null) {
  return location ? executionLocationLabels[location] : '—'
}

const providerLabels: Record<string, string> = { get local() { return tx("Agent yerel") }, get central() { return tx("Merkezi depolama") }, sftp: 'SFTP', 'google-drive': 'Google Drive', s3: 'S3', smb: 'SMB / NAS' }

/** Short plain-language name of a storage provider id; an id this UI does not know is shown as is. */
export function storageProviderLabel(providerType: string) {
  return Object.hasOwn(providerLabels, providerType) ? providerLabels[providerType] : providerType
}

export function testModeLabel(mode: TestMode) {
  return testModeLabels[mode]
}

/** The semantics of disabling, straight from the API contract: the confirm dialog and the platform page both state them. */
export const disableEffects: readonly string[] = [
  'Bu hedefi kullanan yeni yedeklemeler (elle başlatılan ve zamanlanmış) başlatılamaz.',
  'Zaten başlamış çalışmalar sürer ve Replica\'larını yayımlar.',
  'Mevcut Replica\'lar silinmez ve kullanılabilir kalır: indirme, geri yükleme, saklama süresine göre silme ve kota hesabı değişmeden devam eder.',
]

/** Plain-language meaning of the platform lock, shown wherever the lock is applied or displayed. */
export const platformLockMeaning = 'Platform kilidi, platform yöneticisinin bir depolama alanını yeni yedeklemelere kapatmasıdır; sahibin etkin / devre dışı tercihi değişmez.'
export const platformLockState = 'Platform yöneticisi bu depolama alanını kilitledi; kilit kalkana kadar yeni yedeklemeler için kullanılamaz.'

export const enableEffect = 'Etkinleştirilince bu hedefe yeni backup\'lar yeniden başlatılabilir.'

export const SECRET_PRESENT_LABEL = 'Kimlik bilgisi kayıtlı'
export const SECRET_ABSENT_LABEL = 'Yok'

export function secretStatusLabel(connection: Pick<ConnectionView, 'hasSecret'>) {
  return connection.hasSecret ? tx(SECRET_PRESENT_LABEL) : tx(SECRET_ABSENT_LABEL)
}

function configurationValue(value: ConfigurationValue, kind?: string) {
  if (value === null || value === '') return '—'
  if (kind === 'Boolean' || value === 'true' || value === 'false') return value === 'true' ? tx('Evet') : tx('Hayır')
  return String(value)
}

const implicitConfigLabels: Record<string, string> = {
  reauthorizationRequired: 'Yeniden yetkilendirme gerekli',
}

/** Label/value pairs of the safe configuration, labelled from the descriptor when it is known. Never touches secrets: the API carries none. */
export function configurationSummary(connection: Pick<ConnectionView, 'configuration'>, descriptor?: Pick<ProviderDescriptor, 'configFields'>) {
  return Object.entries(connection.configuration ?? {})
    .filter(([name]) => name !== 'site' && name !== 'mediaClass')
    .map(([name, value]) => {
      const field = descriptor?.configFields.find((f) => f.name === name)
      const labelKey = field?.label ?? (Object.hasOwn(implicitConfigLabels, name) ? implicitConfigLabels[name] : undefined)
      return {
        name,
        label: tx(labelKey) ?? name,
        value: configurationValue(value, field?.kind),
      }
    })
}


/** Tenant creation is offered only for an Available provider the tenant may create and while it is below the per-tenant limit. */
export function tenantCreateState(provider: ProviderDescriptor, connections: readonly ConnectionView[]): { creatable: boolean; reason: string | null } {
  if (provider.availability !== 'Available') return { creatable: false, reason: tx('Yakında / henüz kullanılamaz') }
  if (!provider.tenantCreatable) return { creatable: false, reason: tx('Platform tarafından yönetilir; tenant bağlantı ekleyemez') }
  const count = connections.filter((connection) => connection.providerType === provider.providerType).length
  if (provider.maxConnectionsPerTenant !== null && count >= provider.maxConnectionsPerTenant) return { creatable: false, reason: tx("Bağlantı sınırına ulaşıldı ({0})", { "0": provider.maxConnectionsPerTenant }) }
  return { creatable: true, reason: null }
}

export function isPlatformCreatable(provider: ProviderDescriptor) {
  return provider.availability === 'Available' && provider.platformCreatable
}

/** The request field the backend rejected (`name`, `configuration.<field>`, `secret.<field>`, `quotaScope`...), when it named one. */
export function errorField(error: unknown): string | undefined {
  return error instanceof ApiError ? error.field : undefined
}

/** `configuration.<field>` / `secret.<field>` error field -> the bare field name, for aria-invalid on the matching input. */
export function invalidFieldName(error: unknown, prefix: 'configuration' | 'secret'): string | undefined {
  const field = errorField(error)
  return field?.startsWith(`${prefix}.`) ? field.slice(prefix.length + 1) : undefined
}

/** What a destination holds, for the collapsed technical details: the friendly size and share first, then the exact byte count. */
export function footprintItems(connection: Pick<ConnectionView, 'storedBytes' | 'replicaCount'>, total: number): TechnicalItem[] {
  const share = total > 0 ? Math.round((connection.storedBytes / total) * 100) : 0
  return [
    { label: tx("Saklanan veri"), value: formatBytes(connection.storedBytes) },
    { label: tx("Replica"), value: `${connection.replicaCount.toLocaleString(currentLocale())} ${tx("Replica")}` },
    { label: tx("Tenant'taki payı"), value: tx('%{0}', { '0': share.toLocaleString(currentLocale()) }) },
    { label: tx("Tam boyut (bayt)"), value: connection.storedBytes.toLocaleString(currentLocale()) },
  ]
}
