import { tx } from '@/lib/i18n'
import type { StatusLevel } from '@/lib/status'
import { ApiError } from '@/lib/api/client'
import type { TechnicalItem } from '@/components/ui/technical-details'
import { formatBytes, formatNumber, formatPercent } from '@/lib/format'
import type {
  ConnectionTest, ConnectionView, ExecutionLocation, ProviderDescriptor, ProviderTopology, TestMode,
  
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
  get secret_undecryptable() { return tx("Kayıtlı kimlik bilgileri okunamıyor (şifreleme anahtar halkası kaybolmuş veya değiştirilmiş olabilir); kimlik bilgisini yeniden ayarlayın.") },
  get access_denied() { return tx("Depolama erişim izni reddedildi.") },
  get folder_is_link() { return tx("Klasör bir bağlantı; gerçek klasörü girin.") },
  get invalid_configuration() { return tx("Depolama yapılandırması geçersiz.") },
  get storage_share_not_found() { return tx("Paylaşım sunucuda bulunamadı. Paylaşım adını kontrol edin.") },
  get storage_folder_not_found() { return tx("FTP klasörü sunucuda bulunamadı. Klasör yolunu kontrol edin.") },
  get tls_not_offered() { return tx("FTP sunucusu TLS sunmuyor. Düz FTP'ye geçilmez.") },
  get certificate_untrusted() { return tx("FTP sunucusunun sertifikası güvenilir değil. Onaylamak için SHA256 parmak izini girin.") },
  get certificate_mismatch() { return tx("FTP sunucusunun sertifikası kayıtlı parmak iziyle uyuşmuyor. Sertifika değişmiş olabilir; yeni parmak izini girmeden önce sunucuyu doğrulayın.") },
  get tls_session_reuse_required() { return tx("FTPS sunucusu veri bağlantısında TLS oturumu yeniden kullanımı istiyor. Sunucu adresini IP adresi yerine ana bilgisayar adıyla girin.") },
  get insufficient_space() { return tx("Depolamada yeterli boş alan yok.") },
  get integrity_mismatch() { return tx("Yazılan veri doğrulanamadı (checksum uyuşmuyor).") },
  get not_supported() { return tx("Depolama bu işlemi desteklemiyor.") },
  get io_error() { return tx("Depolama dosya işlemi tamamlanamadı.") },
  get unexpected() { return tx("Test beklenmeyen bir nedenle tamamlanamadı.") },
  get host_key_mismatch() { return tx("SFTP sunucu anahtarı parmak izi uyuşmuyor. Güvenilir kanaldan doğrulamadan değiştirmeyin.") },
  get authentication_failed() { return tx("Depolama kimlik doğrulaması başarısız. Kullanıcı adını ve yeni kimlik bilgisini kontrol edin.") },
  get unsupported_security() { return tx("Paylaşım, platformun desteklemediği bir oturum açma veya şifreleme yöntemi gerektiriyor.") },
  get timeout() { return tx("Depolama bağlantısı zaman aşımına uğradı.") },
  get network_denied() { return tx("Depolama sunucusuna erişim ağ güvenlik politikası tarafından engellendi. Özel ağ için platform yöneticisinden izin isteyin.") },
  get network_unavailable() { return tx("Depolama sunucusuna ağ üzerinden ulaşılamıyor.") },
}

export function testMessage(test: Pick<ConnectionTest, 'code' | 'message'>): string {
  return test.code && Object.hasOwn(testMessages, test.code) ? testMessages[test.code]! : tx('Unknown storage test result.')
}

export function testTechnical(test: Pick<ConnectionTest, 'code' | 'message'>): TechnicalItem[] {
  return [
    ...(test.code ? [{ label: tx('Hata kodu'), value: test.code }] : []),
    ...(test.message ? [{ label: tx('Sunucu mesajı'), value: test.message }] : []),
  ]
}

export function capabilityLabel(capability: string): string {
  return Object.hasOwn(capabilityLabels, capability) ? capabilityLabels[capability]! : capability
}

export function connectionDisplayName(connection: Pick<ConnectionView, 'name' | 'providerType' | 'isDefault'>): string {
  if (connection.isDefault && connection.providerType === 'local' && connection.name === 'Local') return tx('Yerel disk')
  if (connection.isDefault && connection.providerType === 'central' && connection.name === 'Managed Storage') return tx('Merkezi depolama')
  return connection.name
}

export function connectionProviderLabel(connection: Pick<ConnectionView, 'name' | 'providerType' | 'isDefault' | 'providerDisplayName'>): string | null {
  const provider = tx(connection.providerDisplayName)
  return provider === connectionDisplayName(connection) ? null : provider
}

export const showsDefaultBadge = (connection: Pick<ConnectionView, 'providerType' | 'isDefault'>) => connection.isDefault && connection.providerType === 'local'

export type Health = { key: 'disabled' | 'reauthorize' | 'failed' | 'untested' | 'agent-side' | 'healthy'; label: string; level: StatusLevel }

export function connectionHealth(connection: Pick<ConnectionView, 'effectiveEnabled' | 'lastTest' | 'providerType' | 'hasSecret' | 'configuration'>): Health {
  if (!connection.effectiveEnabled) return { key: 'disabled', label: tx('Devre dışı'), level: 'attention' }
  if (connection.configuration?.reauthorizationRequired === 'true' || (connection.providerType === 'google-drive' && !connection.hasSecret)) return { key: 'reauthorize', label: connection.configuration?.reauthorizationRequired === 'true' ? tx('Yeniden yetkilendirme gerekli') : tx('Yetkilendirme gerekiyor'), level: 'attention' }
  const test = connection.lastTest
  if (!test) return { key: 'untested', label: tx('Test edilmedi'), level: 'neutral' }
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
  return topology ? topologyLabels[topology] : '-'
}

export function executionLocationLabel(location: ExecutionLocation | null) {
  return location ? executionLocationLabels[location] : '-'
}

const providerLabels: Record<string, string> = { get local() { return tx("Agent yerel") }, get central() { return tx("Merkezi depolama") }, sftp: 'SFTP', 'google-drive': 'Google Drive', s3: 'S3', smb: 'SMB / NAS', ftp: 'FTP / FTPS' }

export function storageProviderLabel(providerType: string) {
  return Object.hasOwn(providerLabels, providerType) ? providerLabels[providerType]! : providerType
}

export function testModeLabel(mode: TestMode) {
  return testModeLabels[mode]
}

export const disableEffects: readonly string[] = [
  'Bu hedefi kullanan yeni yedeklemeler (elle başlatılan ve zamanlanmış) başlatılamaz.',
  'Zaten başlamış çalışmalar sürer ve Replica\'larını yayımlar.',
  'Mevcut Replica\'lar silinmez ve kullanılabilir kalır: indirme, geri yükleme, saklama süresine göre silme ve kota hesabı değişmeden devam eder.',
]

export const platformLockMeaning = 'Platform kilidi, platform yöneticisinin bir depolama alanını yeni yedeklemelere kapatmasıdır; sahibin etkin / devre dışı tercihi değişmez.'
export const platformLockState = 'Platform yöneticisi bu depolama alanını kilitledi; kilit kalkana kadar yeni yedeklemeler için kullanılamaz.'

export const enableEffect = 'Etkinleştirilince bu hedefe yeni backup\'lar yeniden başlatılabilir.'

export const SECRET_PRESENT_LABEL = 'Kimlik bilgisi kayıtlı'
export const SECRET_ABSENT_LABEL = 'Yok'

export function secretStatusLabel(connection: Pick<ConnectionView, 'hasSecret'>) {
  return connection.hasSecret ? tx(SECRET_PRESENT_LABEL) : tx(SECRET_ABSENT_LABEL)
}

function configurationValue(value: string, kind?: string) {
  if (value === null || value === '') return '-'
  if (kind === 'Boolean' || value === 'true' || value === 'false') return value === 'true' ? tx('Evet') : tx('Hayır')
  return String(value)
}

const implicitConfigLabels: Record<string, string> = {
  reauthorizationRequired: 'Yeniden yetkilendirme gerekli',
}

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

export function errorField(error: unknown): string | undefined {
  return error instanceof ApiError ? error.field : undefined
}

export function invalidFieldName(error: unknown, prefix: 'configuration' | 'secret'): string | undefined {
  const field = errorField(error)
  return field?.startsWith(`${prefix}.`) ? field.slice(prefix.length + 1) : undefined
}

export function footprintItems(connection: Pick<ConnectionView, 'storedBytes' | 'replicaCount'>, total: number): TechnicalItem[] {
  const share = total > 0 ? Math.round((connection.storedBytes / total) * 100) : 0
  return [
    { label: tx("Saklanan veri"), value: formatBytes(connection.storedBytes) },
    { label: tx("Replica"), value: `${formatNumber(connection.replicaCount)} ${tx("Replica")}` },
    { label: tx("Tenant'taki payı"), value: formatPercent(share) },
    { label: tx("Tam boyut (bayt)"), value: formatNumber(connection.storedBytes) },
  ]
}
