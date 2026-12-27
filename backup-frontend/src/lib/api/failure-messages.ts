import { tx } from '@/lib/i18n'
import { ApiError } from './client'
import { isWebAuthnSupported } from '@/features/auth/webauthn'
import { DesktopRequiredError } from '@/lib/desktop-only'
import type { TechnicalItem } from '@/components/ui/technical-details'
import { codeMessages } from './failure-code-messages'

const messages: Record<string, string> = {
  get identity_taken() { return tx('Kullanıcı adı veya e-posta zaten kullanılıyor.') },
  get tenant_name_taken() { return tx('Bu adla bir çalışma alanı zaten var. Farklı bir ad girin.') },
  get storage_area_unavailable() { return tx('Depolama alanı kullanılamıyor. Platform yöneticisi bir depolama alanı eklemeli.') },
  get area_disabled() { return tx('Seçilen depolama alanı devre dışı. Etkin bir alan seçin.') },
  get workspace_busy() { return tx('Çalışma alanında süren bir yedekleme, geri yükleme veya açık bir yükleme oturumu var. İşlemler bitince yeniden deneyin.') },
  get mount_access_active() { return tx('Çalışma alanına doğrudan disk erişimi açık. Erişimi kapatıp yeniden deneyin.') },
  get move_in_progress() { return tx('Bu çalışma alanı için zaten bir taşıma sürüyor.') },
  get previous_move_uncleaned() { return tx('Önceki başarısız taşımanın temizliği bitmedi. Temizliği yeniden deneyin.') },
  get same_area() { return tx('Kaynak ve hedef depolama alanı aynı.') },
  get area_not_found() { return tx('Seçilen depolama alanı bulunamadı.') },
  get area_has_pending_move() { return tx('Bu depolama alanında süren bir taşıma var; silinemez veya yolu değiştirilemez.') },
  get area_has_workspaces() { return tx('Bu depolama alanında çalışma alanı var; önce çalışma alanlarını başka bir alana taşıyın.') },
  get storage_moving() { return tx('Depolama taşıması sürüyor. Bitince yeniden deneyin.') },
  get move_not_found() { return tx('Taşıma kaydı bulunamadı.') },
  get move_not_retryable() { return tx('Bu taşımanın temizliği yeniden denenemez.') },
  get platform_admin_membership_not_allowed() { return tx('Platform yöneticisinin çalışma alanı üyeliği olamaz.') },
  get user_admin_membership_required() { return tx('Kullanıcı yöneticisi için en az bir çalışma alanı seçin.') },
  get DirectPathUnavailable() { return tx('DirectPathUnavailable: Doğrudan Agent bağlantısı veya güvenli diske yazma desteği kullanılamıyor. Backend aktarımına geçilmez.') },
  get replica_unavailable() { return tx("Replica şu anda indirme için kullanılamıyor.") },
  get not_retryable() { return tx('Bu kopyanın silinmesi yeniden denenemez.') },
  get deletion_not_ready() { return tx('Silme henüz zorla bitirilemez. Bazı kopyaların silme denemesi sürüyor veya bekleme süresi dolmadı.') },
  get deletion_not_requested() { return tx('Süren bir silme isteği yok.') },
  get replica_not_found() { return tx("Replica bulunamadı veya bu Backup altında erişilemiyor.") },
  get storage_read_not_supported() { return tx("Storage Provider güvenli indirmeyi desteklemiyor.") },
  get integrity_mismatch() { return tx("Dosya checksum doğrulaması başarısız. İndirme tamamlanmadı.") },
  get download_expired() { return tx("İndirme oturumunun süresi doldu. Yeni bir indirme başlatın.") },
  get download_interrupted() { return tx("İndirme kesildi. Yeni bir indirme başlatın.") },
  get transfer_failed() { return tx("Dosya aktarımı başarısız oldu. Yeni bir indirme başlatın.") },
  get DatabaseUnavailable() { return tx("Database bağlantısı geçici olarak kullanılamıyor.") },
  get DatabaseNotFound() { return tx("Database bulunamadı. Kaynak yapılandırmasını kontrol edin.") },
  get not_cancellable() { return tx("Silme iptal edilemez; fiziksel silme başlamış veya bekleyen bir istek yok.") },
  get restore_path() { return tx("Başka geri yükleme noktaları bu yedeğe ihtiyaç duyuyor. Önce bu yedekten sonra alınan fark ve işlem günlüğü yedeklerini en yenisinden başlayarak silin ya da saklama süresinin bunları kaldırmasını bekleyin. Süren bir geri yükleme bu yedeği kullanıyorsa, bitince yeniden deneyin.") },
  get already_deleted() { return tx("Bu backup dosyalarının tüm replikaları zaten silindi.") },
  get restore_exceeds_quota() { return tx("Silme iptal edilirse depolama kotası aşılır; yedek geri alınamadı. Önce yer açın.") },
  get full_schedule_required() { return tx('Fark veya işlem günlüğü yedekleri için tam yedek zamanlaması açık olmalı.') },
  get agent_unavailable() { return tx("Agent kullanılamıyor. Agent'ın tekrar bağlanması bekleniyor.") },
  get storage_unavailable() { return tx("Storage geçici olarak kullanılamıyor.") },
  get access_denied() { return tx("Storage erişim izni reddedildi.") },
  get io_error() { return tx("Storage dosya işlemi tamamlanamadı.") },
  get verification_failed() { return tx("Fiziksel dosyanın silindiği doğrulanamadı.") },
  get PermissionDenied() { return tx("İşlem için gerekli izinler bulunmuyor.") },
  get AuthenticationFailed() { return tx("Database kimlik doğrulaması başarısız oldu. Credential referansını kontrol edin.") },
  get 'restore-role-privilege'() { return tx('Girilen PostgreSQL kullanıcısı bu geri yüklemeye yetmiyor: nesne sahipliklerini, erişim izinlerini ve eklentileri korumak için süper kullanıcı (superuser) gerekir. Doğrulama amaçlı geri yüklemede CREATEDB yetkisi yeterlidir.') },
  get server_tls_unavailable() { return tx('Sunucu şifreli bağlantıyı desteklemiyor. Sunucuya TLS ekleyin ya da "Bağlantıyı şifrele"yi kapatın (parolanız ağda açık gidebilir).') },
  get ServerCertificateUntrusted() { return tx("Sunucunun sertifikası doğrulanamadı.") },
  get ServerTlsUnavailable() { return tx('Sunucu şifreli bağlantıyı desteklemiyor. Sunucuya TLS ekleyin ya da "Bağlantıyı şifrele"yi kapatın (parolanız ağda açık gidebilir).') },
  get StorageAuthenticationFailed() { return tx("Storage kullanıcı adı veya parola/anahtar reddedildi. Bağlantının kimlik bilgilerini kontrol edin.") },
  get StorageHostKeyMismatch() { return tx("SFTP sunucusunun SSH anahtarı kayıtlı parmak iziyle uyuşmuyor; kimlik bilgisi gönderilmedi. Sunucuyu doğrulamadan parmak izini değiştirmeyin.") },
  get WalSegmentRemoved() { return tx('PostgreSQL sunucusu, fiziksel yedeğin hâlâ ihtiyaç duyduğu WAL dosyalarını sildi. Yedekleme bilgisayarında PostgreSQL yedekleme modunu "Streaming" yapın ya da sunucuda wal_keep_size değerini artırın.') },
  get SnapshotFailed() { return tx("Kaynağın anlık görüntüsü (snapshot) alınamadı.") },
  get StagingInvalid() { return tx("Staging dizini veya SQL Server dosya eşlemesi geçersiz.") },
  get StagingDiskFull() { return tx("Yedekleme bilgisayarının geçici klasöründe yer kalmadı.") },
  get ResultRefused() { return tx("Sunucu sonucu kabul etmedi: yedekleme bilgisayarındaki program bu sunucuyla uyuşmuyor. Yedekleme programını güncelleyip işlemi yeniden başlatın.") },
  get download_result_refused() { return tx("Sunucu sonucu kabul etmedi: yedekleme bilgisayarındaki program bu sunucuyla uyuşmuyor. Yedekleme programını güncelleyip işlemi yeniden başlatın.") },
  get result_refused() { return tx("Sunucu sonucu kabul etmedi: yedekleme bilgisayarındaki program bu sunucuyla uyuşmuyor. Yedekleme programını güncelleyip işlemi yeniden başlatın.") },
  get ResultNotAccepted() { return tx("Sunucu işlemin sonucunu kabul etmedi. İşlemi yeniden başlatın; tekrarlarsa sistem yöneticinize başvurun.") },
  get download_result_not_accepted() { return tx("Sunucu işlemin sonucunu kabul etmedi. İşlemi yeniden başlatın; tekrarlarsa sistem yöneticinize başvurun.") },
  get result_not_accepted() { return tx("Sunucu işlemin sonucunu kabul etmedi. İşlemi yeniden başlatın; tekrarlarsa sistem yöneticinize başvurun.") },
  get ServerOutdated() { return tx("Yedekleme bilgisayarındaki program sunucudan daha yeni olduğu için sonuç kabul edilmedi. Sistem yöneticinizden sunucuyu güncellemesini isteyin.") },
  get AgentNotConfigured() { return tx("Yedekleme bilgisayarındaki program bu yedek için hazır değil: geçici klasör, yedek klasörü, seçilen depolama veya veritabanı araçları eksik. Programı yeniden kurun veya depolama ayarını kontrol edin.") },
  get AgentLost() { return tx("Agent bağlantısı kaybedildi; bu attempt tamamlanamadı.") },
  get ScheduleGraceExpired() { return tx("Zamanlanan backup için tolerans süresi doldu.") },
  get storage_not_configured() { return tx("Storage yapılandırılmamış.") },
  get StorageUnavailable() { return tx("Storage geçici olarak kullanılamıyor.") },
  get StorageScopeNotConfigured() { return tx("Merkezi depolama kapsamı tanımlı değil. Platform yöneticisi ayarlamalı.") },
  get NetworkDenied() { return tx('Bu depolama hedefi ağ güvenlik politikası tarafından engellendi. Hedef adresi ve depolama ayarlarını kontrol edin.') },
  get StorageWriteFailed() { return tx("Backup storage alanına yazılamadı.") },
  get QuotaExceeded() { return tx("Gerçek backup boyutu kesin depolama kotasında kullanılabilir alanı aşıyor; hedefe yükleme reddedildi.") },
  get StorageInsufficientSpace() { return tx("Hedef depolamada bu yedek için yeterli boş alan yok; yükleme disk dolmadan önce reddedildi.") },
  get ReplicaVerificationFailed() { return tx("Storage kopyası doğrulanamadı.") },
  get VerificationFailed() { return tx("Backup doğrulaması başarısız oldu.") },
  get HashFailed() { return tx("Checksum hesaplanamadı.") },
  get SqlBackupFailed() { return tx("SQL Server backup işlemi başarısız oldu.") },
  get FileAccessDenied() { return tx("Yedeklenecek bir dosya veya klasör izin eksikliği nedeniyle okunamadı.") },
  get FileLocked() { return tx("Yedeklenecek bir dosya başka bir program tarafından kullanıldığı için okunamadı.") },
  get FileBackupFailed() { return tx("Dosya yedekleme işlemi tamamlanamadı.") },
  get PreCheckFailed() { return tx("Backup ön kontrolleri başarısız oldu.") },
  get InvalidConfiguration() { return tx("Backup yapılandırması geçersiz.") },
  get UnsupportedCapability() { return tx("Agent veya SQL Server istenen özelliği desteklemiyor.") },
  get OperationTimedOut() { return tx("İşlem zaman aşımına uğradı.") },
  get InternalError() { return tx("İşlem tamamlanamadı. Sistem yöneticisiyle iletişime geçin.") },
  get ChainAnchorMissing() { return tx("Bu yedeğin dayandığı tam yedek artık yok, bu yüzden yedek saklanmadı. Yeni bir tam yedek alın.") },
  get system_database_master() { return tx("master sistem veritabanı yalnızca düz tam yedeklenebilir. Başka bir veritabanı seçin ya da diğer yedek türlerini kaldırın.") },
  get system_database_tempdb() { return tx("tempdb sistem veritabanı yedeklenemez. Başka bir veritabanı seçin.") },
  get system_database_model() { return tx("model sistem veritabanı yalnızca düz tam yedeklenebilir. Başka bir veritabanı seçin ya da diğer yedek türlerini kaldırın.") },
  get database_snapshot() { return tx("Veritabanı anlık görüntüsü yalnızca düz tam yedeklenebilir. Kaynak veritabanını seçin.") },
  get chain_copy_only() { return tx("Yalnızca kopya (copy-only) işi fark veya işlem günlüğü yedeği alamaz. Copy-only seçeneğini kapatın ya da bu türleri kaldırın.") },
  get chain_job_exists() { return tx("Bu veritabanının yedek zincirini başka bir iş tutuyor. Yedek türlerini o işe ekleyin ya da o işi devre dışı bırakın.") },
  get chain_required() { return tx("Henüz dayanılacak bir tam yedek yok. Önce tam yedek alın.") },
  get chain_anchor_missing() { return tx("Bu yedeğin dayanacağı tam yedek artık yok. Yeni bir tam yedek alın.") },
  get ChainBroken() { return tx('Bu yedeğin zinciri koptu, bu yüzden yedek saklanmadı. Yeni bir tam yedek alın.') },
  get 'replica-missing'() { return tx('Yedek kopyası depolamada bulunamadı.') },
  get 'replica-size-mismatch'() { return tx('Kopyanın boyutu yedekle eşleşmiyor.') },
  get 'replica-checksum-mismatch'() { return tx('Kopyanın içeriği yedekle eşleşmiyor.') },
  get 'replica-read-failed'() { return tx('Yedek kopyası okunamadı.') },
  get 'artifact-key-unavailable'() { return tx('Yedeğin şifre çözme anahtarı alınamadı.') },
  get 'artifact-authentication-failed'() { return tx('Şifreli yedeğin bütünlüğü doğrulanamadı.') },
  get 'source-checksum-mismatch'() { return tx('Çözülen yedek özgün dosyayla eşleşmiyor.') },
  get 'log-coverage'() { return tx('İşlem günlüğü yedeklerinde bir boşluk var; bu zincir artık kesintisiz geri yüklenemez.') },
  get 'log-fork'() { return tx('İşlem günlüğü yedekleri farklı bir veritabanı geçmişine ait; bu zincir artık kesintisiz geri yüklenemez.') },
  get 'differential-base'() { return tx('Fark yedeği dayandığı tam yedekle eşleşmiyor; bu zincir artık kesintisiz geri yüklenemez.') },
  get 'required-member'() { return tx('Zincirin gerekli bir yedeği artık yok; kesintisiz geri yükleme yapılamaz.') },
  get 'external-full'() { return tx('Başka bir araçtan alınan tam yedek zinciri kesti; kesintisiz geri yükleme yapılamaz.') },
  get 'external-log'() { return tx('Başka bir araçtan alınan işlem günlüğü yedeği zinciri kesti; kesintisiz geri yükleme yapılamaz.') },
  get 'reset-fork'() { return tx('Veritabanı kurtarma geçmişi sıfırlandı; bu zincir artık kesintisiz geri yüklenemez.') },
  get recovery_model_simple() { return tx("Veritabanı SIMPLE kurtarma modelinde, işlem günlüğü yedeği alınamaz. Modeli FULL yapıp yeni bir tam yedek alın ya da işlem günlüğü yedeğini kaldırın.") },
  get recovery_model_unknown() { return tx("Veritabanının kurtarma modeli henüz bilinmiyor. Önce tam yedek alın.") },
  get agent_backup_type_unsupported() { return tx("Yedekleme bilgisayarındaki program bu yedek türünü desteklemiyor. Programı güncelleyin.") },
  get backup_type_not_in_plan() { return tx("İşin planında bu yedek türü yok. Plana ekleyin ya da başka bir tür seçin.") },
  get copy_only_confirmation_required() { return tx("Bu veritabanının zaten bir yedek zinciri var. Copy-only işi onaylayın ya da yedek türlerini mevcut işe ekleyin.") },
  get active_run() { return tx('Bu iş için zaten süren bir yedekleme vardı, bu yüzden atlandı.') },
  get grace_elapsed() { return tx('Yedekleme bilgisayarı çevrimdışıydı ve gecikme payı doldu.') },
  get superseded_by_later_occurrence() { return tx('Daha sonraki bir zamanlama bunun yerine geçti; yeni yedekleme başlatılmadı.') },
  get job_disabled() { return tx('İş devre dışı olduğu için bu zamanlama atlandı.') },
  get schedule_disabled() { return tx('Bu yedek türünün zamanlaması kapalı olduğu için atlandı.') },
  get no_active_chain() { return tx('Etkin bir yedek zinciri olmadığı için atlandı; önce tam yedek alın.') },
  get Cancelled() { return tx("İşlem iptal edildi.") },
  get overlap_skipped() { return tx("Backup zaten çalışıyor.") },
  get quota_exceeded() { return tx("Bu yedek, depolama kotasında kalan alana sığmıyor; yeni yedekleme başlatılmadı. Mevcut yedekler silinmedi ve geri yüklenebilir.") },
  get quota_size_unknown() { return tx("Backup boyutu henüz bilinmediği için kesin depolama kotasında güvenli alan ayrılamadı; yeni backup başlatılmadı. Boyut tahmininin belirlenmesi için yöneticiye başvurun.") },
  get quota_bounded_upload_unsupported() { return tx("Agent, yükleme öncesinde kesin depolama kotasını uygulamayı desteklemiyor; Agent'ı güncelleyin. Yeni backup başlatılmadı.") },
  get subscription_required() { return tx("Etkin bir abonelik bulunmadığı için yeni backup başlatılamadı.") },
  get storage_connection_disabled() { return tx("Hedef depolama bağlantısı devre dışı; yeni backup başlatılamaz.") },
  get storage_connection_unavailable() { return tx("Hedef depolama bağlantısı bulunamadı veya bu Job'un Storage Provider'ına ait değil; yeni backup başlatılamaz.") },
  get multi_destination_execution_not_supported() { return tx("Bu zamanlanmış çalışma, çoklu hedefli yedekleme desteklenmeden önce kaydedilmişti; çalıştırma başlatılmadı ve otomatik olarak yeniden denenmez.") },
  get agent_multi_destination_unsupported() { return tx("İşin Agent'ı çoklu hedefli yedekleme desteği bildirmedi: Agent eski olabilir veya bağlantısını henüz tamamlamamış olabilir (yeni Agent ilk heartbeat'inden birkaç saniye sonra bildirir). Kısa süre sonra yeniden deneyin ya da Agent'ı güncelleyin. Yeni backup başlatılamadı.") },
  get agent_direct_storage_unsupported() { return tx("Bu SFTP/Google Drive hedefi eski relay modunda yapılandırılmış veya Agent doğrudan depolama desteği bildirmedi. Relay kapatıldı: Agent'ı güncelleyin ve hedefi doğrudan aktarım için yeniden kaydedin. Mevcut yedekler etkilenmedi; yeni backup başlatılamadı.") },
  get agent_central_upload_unsupported() { return tx("İş merkezi depolamaya yazıyor ancak İşin Agent'ı HTTPS ile yükleme desteği bildirmedi. Agent'ı güncelleyin ve yapılandırmasında merkezi yüklemeyi açın. Yeni backup başlatılamadı.") },
  get agent_engine_unsupported() { return tx('Agent seçilen yedekleme motorunu desteklemiyor. Agent yeteneklerini kontrol edin veya Agent’ı güncelleyin.') },
  get destination_combination_unsupported() { return tx("İşin hedefleri birlikte çalıştırılamıyor: aynı depolama bağlantısı birden fazla kez kullanılıyor ya da İşin Agent'ı bir hedef türünü veya 3-2-1 denetimini desteklemiyor. Yeni backup başlatılamadı.") },
  get three_two_one_unsatisfied() { return tx("İş 3-2-1 kuralını zorunlu kılıyor ancak hedefleri iki farklı ortam türünü ve uzak konumdaki bir kopyayı kapsamıyor. Depolama bağlantılarının ortam ve konum ayarlarını ile işin kaynak konumunu kontrol edin. Yeni backup başlatılamadı.") },
  get storage_connection_not_found() { return tx("Depolama bağlantısı bulunamadı. Liste güncel olmayabilir.") },
  get storage_connection_name_taken() { return tx("Bu ada sahip bir depolama bağlantısı zaten var.") },
  get administratively_disabled() { return tx("Bağlantı platform tarafından kilitlendi. Tenant tercihi bu kilidi kaldıramaz; platform yöneticisine başvurun.") },
  get connection_limit_reached() { return tx("Bu Storage Provider için bağlantı sınırına ulaşıldı.") },
  get platform_managed() { return tx("Platform yönetimli bağlantıyı yalnızca platform yöneticisi değiştirebilir.") },
  get tenant_managed() { return tx("Tenant yönetimli bağlantı için bu işlemi yalnızca tenant yöneticisi yapabilir.") },
  get platform_managed_provider() { return tx("Bu Storage Provider yalnızca platform tarafından yönetilir; tenant bağlantı ekleyemez.") },
  get connection_in_use() { return tx("Bağlantı hâlâ Replica veya Backup Job tarafından kullanılıyor; silinemez.") },
  get provider_not_available() { return tx("Bu Storage Provider henüz kullanılamıyor.") },
  get secrets_not_supported() { return tx("Bu Storage Provider kimlik bilgisi kabul etmiyor.") },
  get unknown_field() { return tx("Bu Storage Provider için tanımlı olmayan bir alan gönderildi.") },
  get job_overlap() { return tx("Bu Job için başka bir backup çalışıyor.") },
  get attempts_exhausted() { return tx("İzin verilen toplam attempt sayısına ulaşıldı.") },
  get succeeded() { return tx("Başarılı backup tekrar denenemez.") },
  get cancelled() { return tx("İptal edilmiş backup tekrar denenemez.") },
  get SourceInaccessible() { return tx("Kaynak replika okunamadı veya erişilemedi.") },
  get SourceChecksumMismatch() { return tx("Kaynak replika dosya bütünlüğü (SHA-256) uyuşmadı.") },
  get DestinationReadbackFailed() { return tx("Hedef depolama yazma sonrası doğrulama başarısız oldu.") },
  get NoVerifiedSourceAvailable() { return tx("Onarım için doğrulanmış ve erişilebilir kaynak replika bulunamadı.") },
  get UnsupportedSource() { return tx("Seçilen kaynak depolama türü arka plandan aktarımı desteklemiyor.") },
  get AlreadyVerified() { return tx("Bu hedefte zaten doğrulanmış bir replika mevcut.") },
  get TargetConflict() { return tx("Hedefte beklenen içerikle uyuşmayan bir dosya var. Sahipliği doğrulanmadan silinmez; inceleme için karantinaya alındı.") },
  get ArtifactExpired() { return tx("Yedekleme saklama süresi dolduğu için onarım başlatılamaz.") },
  get repair_already_in_progress() { return tx("Bu hedef için devam eden bir onarım işlemi zaten var.") },
  get unauthorized_destination() { return tx("Hedef depolama, bu yedeğin yapılandırma hedefleri arasında yer almıyor.") },
  get in_progress() { return tx("Bir attempt zaten sırada veya çalışıyor.") },
  get invalid_request() { return tx("Girilen değer geçersiz. Yapılandırmayı kontrol edin.") },
  get invalid_cron() { return tx("Cron ifadesi geçersiz. Dakika saat gün ay haftanın-günü formatını kullanın.") },
  get invalid_time_zone() { return tx("Geçerli bir IANA timezone girin.") },
  get invalid_timezone() { return tx("Geçerli bir IANA timezone girin.") },
  get invalid_grace_period() { return tx("Missed-run grace süresi geçersiz.") },
  get invalid_grace() { return tx("Missed-run grace süresi geçersiz.") },
  get delete_started() { return tx("Fiziksel silme başladığı için silme iptal edilemez.") },
  get deletion_in_progress() { return tx("Fiziksel silme başladı; artık iptal edilemez.") },
  get conflicting_policy() { return tx("Zamanlama ayarları birbiriyle çakışıyor. Alanları kontrol edin.") },
  get already_member() { return tx("Bu kullanıcı zaten tenant üyesi.") },
  get member_of_another_tenant() { return tx("Bu kullanıcı başka bir tenant'ın üyesi. Bir kullanıcı yalnızca tek tenant'a bağlı olabilir.") },
  get user_not_found() { return tx("Kullanıcı bulunamadı.") },
  get tenant_not_found() { return tx("Tenant bulunamadı.") },
  get membership_not_found() { return tx("Tenant üyeliği bulunamadı. Liste güncel olmayabilir.") },
  get login_taken() { return tx("Bu kullanıcı adı zaten kullanılıyor.") },
  get agent_not_found() { return tx("Agent bulunamadı.") },
  get enrollment_disabled() { return tx("Yeni Agent kaydı kapalı. Agent kaydı sayfasından kayıt iznini açın.") },
  get invalid_enrollment_token() { return tx("Kayıt token’ı geçersiz.") },
  get enrollment_token_expired() { return tx("Kayıt token’ının süresi doldu. Yeni bir token oluşturun.") },
  get enrollment_token_consumed() { return tx("Kayıt token’ı zaten kullanılmış.") },
  get token_revoked() { return tx("Kayıt token’ı iptal edilmiş.") },
  get invalid_value() { return tx("Girilen değer geçersiz.") },
  get required() { return tx("Zorunlu bir alan boş bırakıldı.") },
  get too_long() { return tx("Girilen değer çok uzun.") },
  get invalid_length() { return tx("Girilen değerin uzunluğu geçersiz.") },
  get plan_not_found() { return tx("Plan bulunamadı. Liste güncel olmayabilir.") },
  get plan_name_taken() { return tx("Bu plan adı zaten kullanılıyor.") },
  get system_plan_immutable() { return tx("Sistem planı değiştirilemez.") },
  get concurrent_update() { return tx("Plan başka bir işlemle aynı anda değiştirildi. Sayfayı yenileyip tekrar deneyin.") },
  get plan_disabled() { return tx("Bu plan devre dışı; yeni atamalarda seçilemez.") },
  get plan_already_assigned() { return tx("Tenant zaten bu planı kullanıyor.") },
  get subscription_not_found() { return tx("Tenant için abonelik bulunamadı.") },
  get subscription_not_active() { return tx("Abonelik etkin değil; askıya alınamaz.") },
  get subscription_not_suspended() { return tx("Abonelik askıda değil; yeniden etkinleştirilemez.") },
  get subscription_not_open() { return tx("Abonelik sona ermiş; yalnızca yeni bir plan atanabilir.") },
  get subscription_expired() { return tx("Abonelik süresi dolmuş; yalnızca yeni bir plan atanabilir.") },
  get invalid_kind() { return tx("Limit türü geçersiz.") },
  get unexpected() { return tx("Bu limit türü için bayt değeri girilemez.") },
  get out_of_range() { return tx("Girilen değer izin verilen aralığın dışında.") },
  get ambiguous() { return tx("Sınırlı boyut ile limitsiz seçeneği birlikte kullanılamaz.") },
  get invalid_characters() { return tx("Girilen değer geçersiz karakterler içeriyor.") },
  get platform_admin_required() { return tx("Platform Administration için PlatformAdmin yetkisi gerekir.") },
  get quota_policy_not_found() { return tx("Kota politikası bulunamadı.") },
  get quota_policy_key_taken() { return tx("Bu kota politikası anahtarı zaten kullanılıyor.") },
  get quota_policy_disabled() { return tx("Bu kota politikası devre dışı; plana atanamaz.") },
  get default_policy_required() { return tx("Varsayılan kota politikası devre dışı bırakılamaz.") },
  get unsupported_scope_kind() { return tx("Bu kapsam türü henüz desteklenmiyor.") },
  get login_expired() { return tx("Kayıtlı veritabanı girişi artık yok. Kullanıcı adını ve parolayı yeniden girin.") },
  get setting_changed() { return tx("Bu ayar siz düzenlerken başkası tarafından değiştirildi. Girdikleriniz duruyor; güncel değeri görmek için Vazgeç deyip ayarı yeniden açın.") },
  get idempotency_conflict() { return tx("Bu istek anahtarı farklı bir işlem için kullanıldı. Formu kapatıp yeniden açın.") },
  get notification_channel_not_found() { return tx("Bildirim kanalı bulunamadı. Liste güncel olmayabilir.") },
  get notification_channel_name_taken() { return tx("Bu ada sahip bir bildirim kanalı zaten var.") },
  get notification_channel_target_taken() { return tx("Bu hedef (adres, URL veya numara) için zaten bir bildirim kanalı var.") },
  get notification_channel_limit_reached() { return tx("Bildirim kanalı sınırına ulaşıldı. Kullanılmayan bir kanalı silin.") },
  get notification_test_rate_limited() { return tx("Bu kanal için saatlik test sınırına (5) ulaşıldı. Daha sonra tekrar deneyin.") },
  get discovery_unsupported() { return tx("Agent sürümü keşfi desteklemiyor. Agent'ı güncelleyin.") },
  get discovery_disabled() { return tx("Bu Agent için veritabanı keşfi kapalı. Ayarlardan etkinleştirin.") },
  get rescan_too_soon() { return tx("Az önce tarama istendi. Birkaç saniye sonra tekrar deneyin.") },
  get credentials_required() { return tx("Önce bu Instance için bir kimlik bilgisi referansı kaydedin.") },
  get scan_superseded() { return tx("Tarama sonucu daha yeni bir tarama tarafından değiştirildi. Sayfayı yenileyin.") },
  get transport_not_configured() { return tx("Bu kanal türü için platform aktarımı yapılandırılmamış. Platform yöneticisine başvurun.") },
  get EncryptionRequired() { return tx("İş şifreleme gerektiriyor ama yedek dosyası şifrelenmeden geldi; dosya yayımlanmadı.") },
  get artifact_not_encrypted() { return tx("Bu yedek dosyası şifreli değil; şifre çözme uygulanamaz.") },
  get key_unavailable() { return tx("Şifreleme anahtarı kullanılamıyor (emekli veya eksik). Dosya yalnızca Platform kurtarma anahtarı ile çevrimdışı çözülebilir.") },
  get artifact_not_found() { return tx("Backup bulunamadı veya bu tenant'a ait değil.") },
  get key_not_found() { return tx("Anahtar sürümü bulunamadı.") },
  get cannot_retire_active_key() { return tx("Etkin anahtar emekli edilemez. Önce anahtarı döndürün.") },
  get already_retired() { return tx("Anahtar zaten emekli edilmiş.") },
  get not_a_public_key() { return tx("Geçerli bir genel anahtar (PUBLIC KEY, SubjectPublicKeyInfo PEM) girin.") },
  get private_key_rejected() { return tx("Özel anahtar kabul edilmez. Yalnızca genel anahtarı girin; özel anahtar sizde kalmalıdır.") },
  get not_rsa() { return tx("Yalnızca RSA genel anahtarları desteklenir.") },
  get too_weak() { return tx("RSA anahtarı en az 4096 bit olmalıdır.") },
}
export type ErrorScope = 'restore' | 'storageConnection' | 'delete' | 'repair' | 'repairRefusal' | 'storageArea' | 'fileBrowse' | 'delivery' | 'fileBackup'
const scopedMessages: Record<ErrorScope, Record<string, string>> = {
  fileBackup: {
    get StagingInvalid() { return tx("Yedekleme programının geçici klasörüne yazılamadı.") },
    get replica_unavailable() { return tx("Bu yedeğin merkezi depolamadaki kopyasına şu anda ulaşılamıyor. Biraz sonra yeniden deneyin veya tüm yedeği indirin.") },
    get key_unavailable() { return tx("Bu yedeğin şifreleme anahtarı kullanılamıyor. Tüm yedeği indirip kurtarma anahtarınızla çevrimdışı açabilirsiniz.") },
    get integrity_mismatch() { return tx("Dosya bütünlüğü doğrulanamadı ve indirme durduruldu. Biraz sonra yeniden deneyin veya yöneticinize başvurun.") },
    get download_unavailable() { return tx("İndirme şu anda başlatılamıyor. Biraz sonra yeniden deneyin.") },
    get invalid_request() { return tx("İstek geçersiz. Sayfayı yenileyip yeniden deneyin.") },
  },
  delivery: {
    get timeout() { return tx('Bildirim gönderimi zaman aşımına uğradı. Biraz sonra yeniden deneyin.') },
    get network_denied() { return tx('Sunucuya erişim ağ güvenlik politikası tarafından engellendi. Platform yöneticisine başvurun.') },
    get unreachable() { return tx('Bildirim sunucusuna ulaşılamadı. Adresi ve ağı kontrol edin.') },
    get feature_disabled() { return tx('Bu özellik şu anda kapalı. Özelliği etkinleştirin.') },
    get secret_unavailable() { return tx('Bildirim kimlik bilgisi kullanılamıyor. Kimlik bilgisini yeniden ayarlayın.') },
    get invalid_endpoint() { return tx('Bildirim adresi geçersiz. Hedef adresi düzeltin.') },
    get insecure_endpoint() { return tx('Bildirim adresi güvenli değil. HTTPS adresi kullanın.') },
  },
  repair: {
    get quota_exceeded() { return tx("Bu kopya depolama kotasında kalan alana sığmıyor; onarım başlatılmadı. Mevcut kopyalar silinmedi.") },
    get subscription_required() { return tx("Etkin bir abonelik bulunmadığı için onarım başlatılamadı.") },
    get storage_connection_disabled() { return tx("Hedef depolama bağlantısı devre dışı; onarım başlatılamaz.") },
    get QuotaExceeded() { return tx("Hedef depolamada bu kopya için yeterli boş alan yok; onarım tamamlanmadı.") },
    get StorageInsufficientSpace() { return tx("Hedef depolamada bu kopya için yeterli boş alan yok; onarım tamamlanmadı.") },
  },
  repairRefusal: {
    get quota_exceeded() { return tx("depolama kotasında yer yok") },
    get subscription_required() { return tx("etkin abonelik yok") },
    get subscription_not_active() { return tx("abonelik etkin değil") },
    get subscription_expired() { return tx("abonelik süresi dolmuş") },
    get storage_moving() { return tx("depolama taşınıyor") },
    get storage_connection_disabled() { return tx("hedef depolama bağlantısı kapalı") },
    get storage_connection_not_found() { return tx("hedef depolama bağlantısı bulunamadı") },
    get storage_connection_unavailable() { return tx("hedef depolama bağlantısına ulaşılamıyor") },
    get quota_size_unknown() { return tx("kopya boyutu bilinmiyor") },
    get quota_bounded_upload_unsupported() { return tx("hedef kotayı uygulayamıyor") },
    get unauthorized_destination() { return tx("hedef, yedeğin yapılandırmasında yok") },
    get ArtifactExpired() { return tx("yedeğin saklama süresi doldu") },
    get artifact_deleted() { return tx("yedek silindi") },
    get NoVerifiedSourceAvailable() { return tx("doğrulanmış sağlam kopya yok") },
    get attempt_not_found() { return tx("yedeği üreten deneme bulunamadı") },
    get run_not_found() { return tx("yedeği üreten çalışma bulunamadı") },
    get artifact_not_found() { return tx("yedek bulunamadı") },
  },
  restore: {
    get 'metadata-unavailable'() { return tx("Hedef sunucunun veritabanı bilgisi okunamadı.") },
    get 'database-name-invalid'() { return tx("Veritabanı adı geçersiz. Ad 1 ile 128 karakter arasında olmalı ve denetim karakteri içermemeli.") },
    get 'database-recovering'() { return tx("Hedef veritabanı şu anda kurtarılıyor; işlem bitince yeniden deneyin.") },
    get 'database-state-unknown'() { return tx("Hedef veritabanının durumu okunamadı.") },
    get 'backup-encrypted-unsupported'() { return tx("Bu yedek şifreli ve hedef sunucu onu geri yükleyemiyor.") },
    get 'database-not-found'() { return tx("Veritabanı sunucuda bulunamadı.") },
    get 'database-not-connectable'() { return tx("Veritabanına bağlanılamıyor; veritabanı çevrimdışı olabilir veya girişin erişimi olmayabilir.") },
  get ReplicaUnavailable() { return tx("Replica geri yükleme için kullanılamıyor.") }, get ArtifactTransferFailed() { return tx("Artifact aktarımı tamamlanamadı.") },
  get ArtifactKeyUnavailable() { return tx("Yedek şifreli ve şifreleme anahtarı kullanılamıyor (anahtar emekli edilmiş olabilir); yedek çözülemedi, geri yükleme başlatılmadı.") },
  get ChecksumMismatch() { return tx("Artifact checksum değeri eşleşmedi.") }, get BackupInvalid() { return tx("Backup doğrulaması başarısız oldu.") },
  get BackupTypeUnsupported() { return tx("Bu backup türü geri yükleme için desteklenmiyor.") }, get IncompatibleVersion() { return tx("Kaynak ve hedef Database motoru sürümleri uyumlu değil.") },
  get FileMappingFailed() { return tx("Database dosya eşlemesi oluşturulamadı.") }, get PreCheckFailed() { return tx("Geri yükleme ön kontrolleri başarısız oldu.") },
  get TargetDatabaseExists() { return tx("Hedef Database zaten var. Yeni Database modu üzerine yazmaz.") }, get TargetDatabaseNotFound() { return tx("Üzerine yazılacak hedef Database bulunamadı.") },
  get TargetInUse() { return tx("Hedef Database kullanımda.") }, get TargetProtected() { return tx("Korunan hedef Database değiştirilemez.") },
  get InsufficientDiskSpace() { return tx("Hedefte yeterli disk alanı yok.") }, get SqlRestoreFailed() { return tx("Database geri yükleme işlemi tamamlanamadı.") },
  get FileTargetNotWritable() { return tx("Hedef klasöre veya dosyalara yazma izni yok.") },
  get FileLocked() { return tx("Hedef dosya başka bir program tarafından kullanıldığı için yazılamadı.") },
  get FileDiskFull() { return tx("Hedef diskte dosya geri yükleme için yeterli boş alan yok.") },
  get FileTargetExists() { return tx("Hedefte aynı adda dosya zaten var; mevcut dosyaların üzerine yazma kapalı.") },
  get FileRestoreFailed() { return tx("Dosya geri yükleme işlemi tamamlanamadı.") },
  get VerificationFailed() { return tx("Backup geri yüklendi ancak geri yüklenen Database bütünlük veya veri okuma kontrollerinden geçemedi.") },
  get ProtocolVersionUnsupported() { return tx("Yedekleme bilgisayarındaki programın sürümü bu geri yüklemeyle uyumlu değil. Programı güncelleyip geri yüklemeyi yeniden başlatın.") },
  get UnsupportedLayout() { return tx("Yedek zincirindeki veritabanı dosyaları tam yedekle uyuşmuyor, zincir geri yüklenemiyor. Daha eski bir nokta seçin ya da yeni bir tam yedek alın.") },
  get confirmation_mismatch() { return tx("Yazdığınız Database adı eşleşmiyor.") }, get retention_not_elapsed() { return tx("Rollback kopyasının koruma süresi henüz dolmadı.") },
  get cleanup_not_applicable() { return tx("Bu işlem için temizlik şu anda uygulanamaz.") },
  get NotClaimed() { return tx("Restore süresi içinde Agent tarafından alınmadı. Hedef değiştirilmedi.") },
  get precheck_rejected() { return tx("Ön kontrol bu geri yükleme ile eşleşmiyor veya başarılı değil. Ön kontrolü yeniden çalıştırın.") },
  get agent_transfer_required() { return tx("Replica başka bir Agent üzerinde. Agentlar arası aktarım desteklenmiyor.") },
  get no_accessible_replica() { return tx("Bu Agent tarafından erişilebilen Replica yok.") }, get replica_not_restorable() { return tx("Replica geri yüklemeye uygun değil.") },
  get replica_not_verified() { return tx("Replica doğrulanmadı.") }, get checksum_unavailable() { return tx("Artifact checksum bilgisi yok.") }, get backup_type_unsupported() { return tx("Backup türü desteklenmiyor.") },
  get source_time_zone_unknown() { return tx("Bu yedek için kaynak sunucunun saat dilimi bilinmiyor, bu yüzden belirli bir zamana dönülemez. En son noktaya dönün ya da yeni bir tam yedek alın.") },
  get overwrite_confirmation_required() { return tx("Üzerine yazmayı hedef Database adıyla onaylayın.") },
  },
  storageConnection: {
    get concurrent_update() { return tx('Bağlantı başka bir işlemle aynı anda değiştirildi. Sayfayı yenileyip tekrar deneyin.') },
    get rotation_test_failed() { return tx('Yeni kimlik bilgisi veya sunucu parmak izi doğrulanamadı. Mevcut bağlantı ve kimlik bilgisi korunuyor.') },
  },
  storageArea: {
    get invalid_path() { return tx("Kök klasör yok veya okunamıyor. API konteynerinde görünen mutlak bir klasör girin.") },
    get path_not_allowed() { return tx('Depolama alanı olarak kullanılamaz.') },
    get path_not_directory() { return tx("Girilen yol bir dosya. Klasör yolu girin.") },
    get path_not_writable() { return tx("Kök klasör yazılabilir değil. Yazma izni verin veya başka klasör seçin.") },
    get root_taken() { return tx("Bu kök zaten kayıtlı. Farklı bir klasör seçin.") },
    get name_taken() { return tx("Bu ad zaten kullanılıyor. Farklı bir ad girin.") },
    get path_overlaps() { return tx("Bu yol başka bir alanla çakışıyor. Çakışmayan bir klasör seçin.") },
    get mount_mismatch() { return tx("Mount kaynağı eşleşmiyor. Doğru kaynağı girin veya kontrolü kapatın.") },
    get invalid_value() { return tx("Alan değeri geçersiz. Ad, kök, rezerv ve mount kaynağını kontrol edin.") },
    get required() { return tx("Mount kontrolü açıkken kaynak gerekir. Kaynağı girin veya kontrolü kapatın.") },
    get unexpected() { return tx("Kontrol kapalıyken mount kaynağı girilemez. Kaynağı temizleyin veya kontrolü açın.") },
    get invalid_request() { return tx("Alan bilgileri geçersiz. Ad, kök klasör ve rezerv değerlerini kontrol edip yeniden deneyin.") },
  },
  fileBrowse: {
    get already_exists() { return tx('Bu adda bir klasör zaten var.') },
    get permission_denied() { return tx('Bu konumda klasör oluşturma izni yok.') },
    get invalid_path() { return tx('Yalnızca klasör adı girin; yol ayırıcı karakter kullanılamaz.') },
    get timeout() { return tx('Klasör oluşturulamadı. Bilgisayarın çevrimiçi olduğundan emin olun.') },
    get unavailable() { return tx('Klasör oluşturulamadı. Bilgisayarın çevrimiçi olduğundan emin olun.') },
    get source_gone() { return tx('Disk veya kaynak artık yok. Bilgisayarı kontrol edin.') },
    get folder_gone() { return tx('Klasör artık yok. Bilgisayardaki klasörü kontrol edin.') },
    get invalid_name() { return tx('Klasör adı en fazla 255 bayt olabilir; yol ayırıcı, kontrol karakteri veya sondaki nokta/boşluk kullanılamaz.') },
    get capability_missing() { return tx('Bu bilgisayardaki yedekleme programı klasör oluşturmayı desteklemiyor. Programı güncelleyin.') },
  },
  delete: {
    get unexpected() { return tx('Silme beklenmeyen bir nedenle tamamlanamadı.') },
    get agent_unavailable() { return tx('Yedekleme bilgisayarına ulaşılamadı.') },
    get agent_revoked() { return tx('Yedekleme bilgisayarının yetkisi iptal edildiği için bu kopya silinemiyor.') },
  },
}
const lookup = (table: Record<string, string>, code: string) => Object.hasOwn(table, code) ? table[code] : undefined
const httpFailureMessage = (code: string) => {
  const status = Number(/^http_(\d{3})$/.exec(code)?.[1])
  if (status === 401 || status === 403) return tx('Bildirim sunucusu kimlik doğrulamasını reddetti. Bildirim ayarlarını kontrol edin.')
  if (status === 404) return tx('Bildirim hedefi bulunamadı. Hedef adresi kontrol edin.')
  if (status === 429) return tx('Bildirim sunucusu çok fazla istek nedeniyle reddetti. Biraz sonra yeniden deneyin.')
  if (status >= 500) return tx('Bildirim sunucusu hata döndürdü. Sunucuyu kontrol edip yeniden deneyin.')
  if (status >= 300) return tx('Bildirim sunucusu isteği reddetti. Bildirim ayarlarını kontrol edin.')
  return undefined
}
const restoreCodeAliases: Record<string, string> = {
  'target-database-exists': 'TargetDatabaseExists',
  'target-database-missing': 'TargetDatabaseNotFound',
  'target-database-protected': 'TargetProtected',
  'target-database-in-use': 'TargetInUse',
  'file-mapping-failed': 'FileMappingFailed',
  'disk-space-insufficient': 'InsufficientDiskSpace',
  'backup-type-unsupported': 'BackupTypeUnsupported',
  'target-version-too-old': 'IncompatibleVersion',
  'authentication-failed': 'AuthenticationFailed',
  'restore-permission-denied': 'PermissionDenied',
  'replica-unavailable': 'ReplicaUnavailable',
  'file-target-not-writable': 'FileTargetNotWritable',
  'file-locked': 'FileLocked',
  'file-disk-full': 'FileDiskFull',
  'file-target-exists': 'FileTargetExists',
  'file-restore-failed': 'FileRestoreFailed',
}
const canonicalCode = (code: string, scope?: ErrorScope) => scope === 'restore' && Object.hasOwn(restoreCodeAliases, code) ? restoreCodeAliases[code]! : code
const knownMessage = (raw: string, scope?: ErrorScope) => {
  const code = canonicalCode(raw, scope)
  return (scope && lookup(scopedMessages[scope], code)) ?? lookup(messages, code) ?? lookup(codeMessages, code) ?? httpFailureMessage(code)
}
const isPlainCode = (code: string) => /^[A-Za-z0-9_.-]{1,80}$/.test(code)

const unknownFailure = () => tx('Beklenmeyen bir sorun oluştu. Biraz sonra yeniden deneyin; sürerse aşağıdaki kodu destek ekibine iletin.')

export function failureMessage(code?: string | null, scope?: ErrorScope): string {
  if (!code) return tx('İşlem başarısız oldu.')
  return knownMessage(code, scope) ?? unknownFailure()
}


export function errorMessage(error: unknown, scope?: ErrorScope): string {
  if (error instanceof ApiError) {
    const code = error.reason ?? error.code
    if (error.status === 401 && (!code || !isPlainCode(code) || knownMessage(code, scope))) return tx('Oturumunuz sona erdi. Yeniden giriş yapın.')
    if (code) return failureMessage(code, scope)
    if (error.status === 403) return tx('Bu işlem için yetkiniz yok.')
    if (error.status === 404) return tx('Kayıt bulunamadı veya bu tenant altında erişilemiyor.')
    if (error.status >= 500) return tx('Sunucu isteği tamamlayamadı. Daha sonra tekrar deneyin.')
    return failureMessage(code)
  }
  return tx('Sunucuya ulaşılamadı. Bağlantınızı kontrol edip tekrar deneyin.')
}

export type FailureAction = 'checkComputer' | 'fixCredentials' | 'manageStorage' | 'backupNow' | 'retry'
export const actionLabel = (action: FailureAction): string => ({
  checkComputer: tx('Bilgisayarı kontrol et'), fixCredentials: tx('Bilgileri düzelt'), manageStorage: tx('Depolamayı yönet'), backupNow: tx('Şimdi yedekle'), retry: tx('Yeniden dene'),
})[action]
const actionSentence = (action: FailureAction): string => ({
  checkComputer: tx('Bilgisayarın açık ve ağa bağlı olduğundan emin olun.'),
  fixCredentials: tx('Bağlantı bilgilerini kontrol edip düzeltin.'),
  manageStorage: tx('Depolama alanı açın veya yeni bir depolama ekleyin.'),
  backupNow: tx('Yedeklemeyi şimdi elle başlatın.'),
  retry: tx('Ayrıntıları kontrol edip yeniden deneyin.'),
})[action]

const codeClasses: Record<Exclude<FailureAction, 'retry'>, readonly string[]> = {
  checkComputer: ['DatabaseUnavailable', 'OperationTimedOut', 'AgentLost', 'agent_unavailable', 'StorageUnavailable', 'storage_unavailable', 'timeout', 'network_unavailable', 'network_denied', 'ConnectionFailed', 'connection_failed', 'unreachable', 'scan_timeout', 'download_agent_unavailable', 'LeaseLost', 'dns_failed', 'connect_failed', 'smtp_unavailable'],
  fixCredentials: ['AuthenticationFailed', 'PermissionDenied', 'StorageAuthenticationFailed', 'StorageHostKeyMismatch', 'authentication_failed', 'permission_denied', 'host_key_mismatch', 'access_denied', 'secret_unavailable', 'secret_missing', 'smtp_auth_failed', 'credentials_required', 'credential_unavailable', 'rotation_test_failed', 'InvalidConfiguration', 'invalid_configuration', 'DatabaseNotFound', 'restore-role-privilege'],
  manageStorage: ['quota_exceeded', 'QuotaExceeded', 'quota_size_unknown', 'insufficient_space', 'StorageInsufficientSpace'],
  backupNow: ['ScheduleGraceExpired'],
}
const classOfCode = new Map(Object.entries(codeClasses).flatMap(([action, codes]) => codes.map(code => [code, action as FailureAction] as const)))

export interface ErrorDescription {
  what: string
  dataImpact?: string
  action?: string
  actionKind?: FailureAction
  technical: TechnicalItem[]
  certificateUntrusted?: boolean
  banner?: boolean
  fieldErrors?: Record<string, string>
}

const certificateGuidance = { action: () => tx("Sunucu sizin sunucunuzsa sertifikasına güvenebilirsiniz; değilse sistem yöneticinize danışın.") }
const isCertificateCode = (code: string | null | undefined) => code === 'ServerCertificateUntrusted' || code === 'server_certificate_untrusted'
const chainBrokenGuidance = { action: () => tx('Yeni bir tam yedek alın.') }
const guidance: Record<string, { dataImpact?: () => string; action?: () => string }> = {
  ServerCertificateUntrusted: certificateGuidance,
  server_certificate_untrusted: certificateGuidance,
  'log-coverage': chainBrokenGuidance,
  'log-fork': chainBrokenGuidance,
  'differential-base': chainBrokenGuidance,
  'required-member': chainBrokenGuidance,
  'external-full': chainBrokenGuidance,
  'external-log': chainBrokenGuidance,
  'reset-fork': chainBrokenGuidance,
  'restore-role-privilege': { action: () => tx('Süper kullanıcı yetkisi olan bir PostgreSQL girişiyle yeniden deneyin.') },
  quota_exceeded: { action: () => tx("Depolama alanı açmak için yöneticinize danışın.") },
  quota_size_unknown: { action: () => tx("Bu işlem yapılamadı.") },
  QuotaExceeded: { action: () => tx("Depolama alanı açmak için yöneticinize danışın.") },
  integrity_mismatch: { action: () => tx("Yeni bir indirme başlatın.") },
  AgentLost: { action: () => tx("Yedekleme bilgisayarının açık ve bağlı olduğunu kontrol edip yeniden deneyin.") },
  connection_in_use: { action: () => tx("Önce bu bağlantıyı kullanan işleri başka bir depolamaya taşıyın.") },
  private_key_rejected: { dataImpact: () => tx("Özel anahtar gönderilmedi ve kaydedilmedi.") },
  plan_already_assigned: { action: () => tx("Farklı bir plan seçin.") },
  plan_disabled: { action: () => tx("Etkin bir plan seçin.") },
  subscription_not_active: { action: () => tx("Abonelik durumu yenilendi; geçerli işlemlerden birini seçin.") },
  subscription_not_suspended: { action: () => tx("Abonelik durumu yenilendi; geçerli işlemlerden birini seçin.") },
  subscription_not_open: { action: () => tx("Yeni bir plan atayın.") },
  subscription_expired: { action: () => tx("Yeni bir plan atayın.") },
  subscription_not_found: { action: () => tx("Önce bir plan atayın.") },
  StorageScopeNotConfigured: { action: () => tx("Platform yöneticisinden merkezi depolama ayarını düzeltmesini isteyin.") },
  FileAccessDenied: { action: () => tx('Yedekleme bilgisayarında bu dosya veya klasörün okuma izinlerini kontrol edin.') },
  FileTargetNotWritable: { action: () => tx('Yedekleme bilgisayarında hedef klasörün yazma izinlerini kontrol edin veya farklı bir konum seçin.') },
}
const guided = (key: string) => Object.hasOwn(guidance, key) ? { dataImpact: guidance[key]!.dataImpact?.(), action: guidance[key]!.action?.() } : undefined
const nextStep = (kind: FailureAction | undefined) => kind && kind !== 'retry' ? actionSentence(kind) : undefined

function technicalItems(error: unknown): TechnicalItem[] {
  if (!(error instanceof ApiError)) return []
  const code = error.reason ?? error.code
  const items: TechnicalItem[] = []
  if (code && isPlainCode(code)) items.push({ label: tx("Hata kodu"), value: code })
  const message = error.backendMessage ?? (error.reason && !isPlainCode(error.reason) ? error.reason : undefined)
  if (message) items.push({ label: tx("Sunucu mesajı"), value: message })
  items.push({ label: tx("HTTP durumu"), value: String(error.status) })
  if (error.field && isPlainCode(error.field)) items.push({ label: tx("Alan"), value: error.field })
  return items
}

export function describeFailure(code: string | null | undefined, scope?: ErrorScope): ErrorDescription {
  const description = describeCode(code, scope)
  return isCertificateCode(code) ? { ...description, certificateUntrusted: true } : description
}

function describeCode(code: string | null | undefined, scope?: ErrorScope): ErrorDescription {
  const what = failureMessage(code, scope)
  const technical = code && isPlainCode(code) ? [{ label: tx("Hata kodu"), value: code }] : []
  const key = code ?? ''
  if (key && !knownMessage(key, scope)) return { what, actionKind: 'retry', technical, banner: true }
  const actionKind = isCertificateCode(key) ? undefined : classOfCode.get(key) ?? (scope === 'restore' ? 'retry' : undefined)
  const resolvedKey = canonicalCode(key, scope)
  return { what, ...(guided(key) ?? guided(resolvedKey) ?? { action: nextStep(actionKind) }), actionKind, technical, banner: true }
}

export function accessDenied(what: string): ErrorDescription {
  return { what, technical: [], banner: true }
}

export const platformOnlyMessage = () => tx('Platform Administration yalnızca PlatformAdmin yetkisi olan kullanıcılar içindir. Tenant yöneticiliği platform erişimi vermez.')

export function notFound(what: string): ErrorDescription {
  return { what, action: tx("Sayfayı yenileyip kaydı listeden yeniden seçin."), technical: [], banner: true }
}

export function describeError(error: unknown, scope?: ErrorScope): ErrorDescription {
  if (error instanceof DesktopRequiredError) return { what: error.message, technical: [], banner: false }
  const what = errorMessage(error, scope)
  const key = error instanceof ApiError ? error.reason ?? error.code ?? '' : ''
  const fieldErrors = error instanceof ApiError && Object.keys(error.fields).length > 0
    ? Object.fromEntries(Object.entries(error.fields).map(([field, code]) => [field, failureMessage(code, scope)]))
    : undefined
  const unknownCode = error instanceof ApiError && key !== '' && !knownMessage(key, scope) && (error.status !== 401 || isPlainCode(key))
  const banner = !(error instanceof ApiError) || error.status >= 500 || unknownCode
  const technical = banner ? technicalItems(error) : []
  const base = { what, technical, banner, ...(fieldErrors && !banner ? { fieldErrors } : {}) }
  const actionKind = classOfCode.get(key)
  const known = guided(key)
  if (known) return { ...base, ...known, actionKind }
  if (!(error instanceof ApiError)) return { ...base, actionKind: 'retry' }
  if (unknownCode) return { ...base, actionKind: 'retry' }
  if (error.status === 401) return { ...base }
  if (actionKind) return { ...base, action: nextStep(actionKind), actionKind }
  if (error.status === 403) return { ...base }
  if (error.status === 404) return { ...base, action: tx("Sayfayı yenileyip kaydı listeden yeniden seçin.") }
  return { ...base, actionKind: error.status >= 500 ? 'retry' : undefined }
}

export function describePasskeyError(error: unknown): ErrorDescription {
  if (error instanceof ApiError) {
    if (error.status === 503 && error.code === 'passkeys_not_configured') {
      return { what: tx("Geçiş anahtarları bu sunucuda henüz yapılandırılmamış."), action: tx("Şifrenizle giriş yapın veya platform yöneticisine başvurun."), technical: [], banner: false }
    }
    if (error.status === 400 && error.code === 'passkey_not_enrolled') {
      return { what: tx("Hesabınızda kayıtlı bir geçiş anahtarı yok."), action: tx("Doğrulama kodu veya kurtarma kodu kullanın."), technical: [], banner: false }
    }
    return describeError(error)
  }
  const name = error instanceof Error ? error.name : ''
  if (name === 'NotAllowedError' || name === 'AbortError') {
    return { what: tx("Geçiş anahtarı işlemi iptal edildi veya zaman aşımına uğradı."), action: tx("Tekrar deneyin. Kayıtlı bir geçiş anahtarınız yoksa şifrenizle giriş yapıp ekleyin."), technical: [], banner: false }
  }
  if (name === 'NotSupportedError' || !isWebAuthnSupported()) {
    return { what: tx("Bu tarayıcı veya cihaz geçiş anahtarlarını desteklemiyor."), action: tx("Şifrenizle giriş yapın veya başka bir tarayıcı ya da cihaz kullanın."), technical: [], banner: false }
  }
  if (name === 'InvalidStateError') {
    return { what: tx("Bu cihazdaki geçiş anahtarı hesabınıza zaten kayıtlı."), action: tx("Başka bir cihaz veya güvenlik anahtarı ile deneyin."), technical: [], banner: false }
  }
  if (name === 'SecurityError') {
    return { what: tx("Geçiş anahtarı bu adreste kullanılamıyor. Adres güvenli (HTTPS) olmalı ve sunucu yapılandırmasıyla eşleşmelidir."), technical: [], banner: false }
  }
  return describeError(error)
}
