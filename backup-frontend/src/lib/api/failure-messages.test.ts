import { describe, expect, it } from 'vitest'
import { ApiError } from './client'
import { changeLanguage } from '@/lib/i18n/runtime'
import { actionLabel, describeError, describeFailure, errorMessage, failureMessage } from './failure-messages'

describe('platform failure messages', () => {
  it.each([
    ['current_password_required', 'Mevcut şifrenizi girin.'],
    ['current_password_incorrect', 'Mevcut şifreniz hatalı.'],
    ['invalid_verification_code', 'Doğrulama kodu hatalı veya süresi dolmuş.'],
    ['security_verification_failed', 'Güvenlik doğrulaması için mevcut şifrenizi veya geçerli bir TOTP kodunu girin.'],
    ['too_many_attempts', 'Çok fazla başarısız deneme; bu işlem geçici olarak kilitlendi. Biraz bekleyip yeniden deneyin.'],
  ])('explains security verification failure %s', (code, expected) => {
    expect(describeError(new ApiError(code === 'too_many_attempts' ? 429 : 400, { error: code })).what).toBe(expected)
  })

  it.each([
    [409, { error: 'already_member' }, 'Bu kullanıcı zaten çalışma alanı üyesi.'],
    [409, { error: 'member_of_another_tenant' }, 'Bu kullanıcı başka bir çalışma alanının üyesi. Bir kullanıcı yalnızca tek çalışma alanına bağlı olabilir.'],
    [404, { error: 'user_not_found' }, 'Kullanıcı bulunamadı.'],
    [404, { error: 'tenant_not_found' }, 'Çalışma alanı bulunamadı.'],
    [404, { error: 'membership_not_found' }, 'Çalışma alanı üyeliği bulunamadı. Liste güncel olmayabilir.'],
    [409, { error: 'login_taken' }, 'Bu kullanıcı adı zaten kullanılıyor.'],
    [403, { error: 'platform_admin_required' }, 'Platform yönetimi için Platform Yöneticisi yetkisi gerekir.'],
    [400, { error: 'invalid_request', field: 'password', code: 'invalid_length' }, 'Girilen değerin uzunluğu geçersiz.'],
    [400, { error: 'invalid_request', field: 'name' }, 'Girilen değer geçersiz. Yapılandırmayı kontrol edin.'],
    [404, { error: 'plan_not_found' }, 'Plan bulunamadı. Liste güncel olmayabilir.'],
    [404, { error: 'subscription_not_found' }, 'Çalışma alanı için abonelik bulunamadı.'],
    [409, { error: 'plan_name_taken' }, 'Bu plan adı zaten kullanılıyor.'],
    [409, { error: 'system_plan_immutable' }, 'Sistem planı değiştirilemez.'],
    [409, { error: 'concurrent_update' }, 'Plan başka bir işlemle aynı anda değiştirildi. Sayfayı yenileyip tekrar deneyin.'],
    [409, { error: 'plan_disabled' }, 'Bu plan devre dışı; yeni atamalarda seçilemez.'],
    [409, { error: 'plan_already_assigned' }, 'Çalışma alanı zaten bu planı kullanıyor.'],
    [409, { error: 'subscription_not_active' }, 'Abonelik etkin değil; askıya alınamaz.'],
    [409, { error: 'subscription_not_suspended' }, 'Abonelik askıda değil; yeniden etkinleştirilemez.'],
    [409, { error: 'subscription_not_open' }, 'Abonelik sona ermiş; yalnızca yeni bir plan atanabilir.'],
    [409, { error: 'subscription_expired' }, 'Abonelik süresi dolmuş; yalnızca yeni bir plan atanabilir.'],
    [400, { error: 'invalid_request', field: 'storageLimit', code: 'required' }, 'Zorunlu bir alan boş bırakıldı.'],
    [400, { error: 'invalid_request', field: 'storageLimit', code: 'ambiguous' }, 'Sınırlı boyut ile limitsiz seçeneği birlikte kullanılamaz.'],
    [400, { error: 'invalid_request', field: 'storageLimit', code: 'out_of_range' }, 'Girilen değer izin verilen aralığın dışında.'],
    [400, { error: 'invalid_request', field: 'storageLimitOverride', code: 'invalid_kind' }, 'Limit türü geçersiz.'],
    [400, { error: 'invalid_request', field: 'storageLimitOverride', code: 'unexpected' }, 'Bu limit türü için bayt değeri girilemez.'],
    [400, { error: 'invalid_request', field: 'name', code: 'invalid_characters' }, 'Girilen değer geçersiz karakterler içeriyor.'],
    [400, { error: 'invalid_request', field: 'endsAt', code: 'invalid_value' }, 'Girilen değer geçersiz.'],
    [409, { error: 'admission_denied', code: 'quota_exceeded' }, 'Bu yedek, depolama kotasında kalan alana sığmıyor; yeni yedekleme başlatılmadı. Mevcut yedekler silinmedi ve geri yüklenebilir.'],
    [409, { error: 'restore_exceeds_quota' }, 'Silme iptal edilirse depolama kotası aşılır; yedek geri alınamadı. Önce yer açın.'],
    [409, { error: 'admission_denied', code: 'quota_size_unknown' }, 'Yedek boyutu henüz bilinmediği için kesin depolama kotasında güvenli alan ayrılamadı; yeni yedekleme başlatılmadı. Boyut tahmininin belirlenmesi için yöneticiye başvurun.'],
    [422, { error: 'storage_error', code: 'QuotaExceeded' }, 'Gerçek yedek boyutu kesin depolama kotasında kullanılabilir alanı aşıyor; hedefe yükleme reddedildi.'],
    [409, { error: 'admission_denied', code: 'quota_bounded_upload_unsupported' }, 'Yedekleme bilgisayarı, yükleme öncesinde kesin depolama kotasını uygulamayı desteklemiyor; yedekleme bilgisayarını güncelleyin. Yeni yedekleme başlatılmadı.'],
    [409, { error: 'admission_denied', code: 'subscription_required' }, 'Etkin bir abonelik bulunmadığı için yeni yedekleme başlatılamadı.'],
    [409, { error: 'admission_denied', code: 'storage_connection_disabled' }, 'Hedef depolama bağlantısı devre dışı; yeni yedekleme başlatılamaz.'],
    [409, { error: 'admission_denied', code: 'storage_connection_unavailable' }, 'Hedef depolama bağlantısı bulunamadı veya bu işin depolama sağlayıcısına ait değil; yeni yedekleme başlatılamaz.'],
    [404, { error: 'storage_connection_not_found' }, 'Depolama bağlantısı bulunamadı. Liste güncel olmayabilir.'],
    [409, { error: 'storage_connection_name_taken' }, 'Bu ada sahip bir depolama bağlantısı zaten var.'],
    [409, { error: 'connection_limit_reached' }, 'Bu depolama sağlayıcısı için bağlantı sınırına ulaşıldı.'],
    [409, { error: 'platform_managed' }, 'Platform yönetimli bağlantıyı yalnızca platform yöneticisi değiştirebilir.'],
    [409, { error: 'tenant_managed' }, 'Çalışma alanı tarafından yönetilen bağlantı için bu işlemi yalnızca çalışma alanı yöneticisi yapabilir.'],
    [409, { error: 'connection_in_use' }, 'Bağlantı hâlâ bir kopya veya yedekleme işi tarafından kullanılıyor; silinemez.'],
    [403, { error: 'platform_managed_provider' }, 'Bu depolama sağlayıcısı yalnızca platform tarafından yönetilir; çalışma alanı bağlantı ekleyemez.'],
    [400, { error: 'invalid_request', field: 'providerType', code: 'provider_not_available' }, 'Bu depolama sağlayıcısı henüz kullanılamıyor.'],
    [400, { error: 'invalid_request', field: 'secret', code: 'secrets_not_supported' }, 'Bu depolama sağlayıcısı kimlik bilgisi kabul etmiyor.'],
    [400, { error: 'invalid_request', field: 'configuration.foo', code: 'unknown_field' }, 'Bu depolama sağlayıcısı için tanımlı olmayan bir alan gönderildi.'],
    [409, { error: 'quota_policy_key_taken' }, 'Bu kota politikası anahtarı zaten kullanılıyor.'],
  ])('maps %s %j', (status, body, text) => {
    expect(errorMessage(new ApiError(status, body))).toBe(text)
  })

  it('keeps generic wording for codeless 403 and 404', () => {
    expect(errorMessage(new ApiError(403))).toBe('Bu işlem için yetkiniz yok.')
    expect(errorMessage(new ApiError(404))).toBe("Kayıt bulunamadı veya bu çalışma alanı kapsamında erişilemiyor.")
  })
})

describe('password validation codes', () => {
  it.each([
    ['password_required', 'Parola gereklidir.'],
    ['password_too_short', 'Parola en az 8 karakter olmalıdır.'],
    ['password_too_long', 'Parola en fazla 1024 karakter olabilir.'],
    ['password_common_or_breached', 'Bu parola çok yaygın veya sızdırılmış listelerde yer alıyor. Farklı bir parola seçin.'],
  ])('maps %s to a field-level message, never the unknown banner', (code, expected) => {
    const description = describeError(new ApiError(400, { error: 'invalid_request', field: 'password', code }))
    expect(description.banner).toBe(false)
    expect(description.fieldErrors).toEqual({ password: expected })
    expect(description.technical).toEqual([])
    const bare = describeError(new ApiError(400, { error: code }))
    expect(bare.banner).toBe(false)
    expect(bare.what).toBe(expected)
  })
})

describe('error description', () => {
  it('is a plain message for every kind of failure, with no generic data reassurance', () => {
    const failures: unknown[] = [new ApiError(401), new ApiError(403), new ApiError(404), new ApiError(409, { error: 'already_member' }), new ApiError(500), new Error('offline')]
    for (const failure of failures) {
      const { what, dataImpact } = describeError(failure)
      expect(what.trim().length).toBeGreaterThan(0)
      expect(dataImpact).toBeUndefined()
    }
  })

  it('keeps the plain message as the first part', () => {
    expect(describeError(new ApiError(500)).what).toBe(errorMessage(new ApiError(500)))
  })

  it('adds a next step only where one is known', () => {
    expect(describeError(new ApiError(500)).action).toBeUndefined()
    expect(describeError(new ApiError(409, { error: 'admission_denied', code: 'quota_exceeded' })).action).toBe('Depolama alanında yer açın.')
  })


  it('maps a known validation error to its field instead of technical details', () => {
    const description = describeError(new ApiError(400, { error: 'invalid_request', field: 'name', code: 'invalid_length' }))
    expect(description.technical).toEqual([])
    expect(description.fieldErrors).toEqual({ name: 'Girilen değerin uzunluğu geçersiz.' })
    expect(describeError(new Error('offline')).technical).toEqual([])
  })

  it('never exposes a code that is not a plain identifier', () => {
    expect(describeError(new ApiError(400, { code: '<script>alert(1)</script>' })).technical.map(item => item.value)).toEqual(['400'])
  })

  it('uses the restore wording for restore failures and the connection wording for connection conflicts', () => {
    expect(errorMessage(new ApiError(409, { error: 'restore_rejected', reason: 'TargetDatabaseExists' }), 'restore')).toBe('Hedef veritabanı zaten var. Yeni veritabanı modu mevcut veritabanının üzerine yazmaz.')
    expect(errorMessage(new ApiError(409, { error: 'concurrent_update' }), 'storageConnection')).toContain('Bağlantı')
    expect(errorMessage(new ApiError(500), 'restore')).toBe(errorMessage(new ApiError(500)))
  })

  it('tells a rejected storage login from a changed SFTP host key and does not call either a database or generic permission problem', () => {
    const login = failureMessage('StorageAuthenticationFailed')
    const hostKey = failureMessage('StorageHostKeyMismatch')
    expect(login).toMatch(/reddedildi/)
    expect(hostKey).toMatch(/parmak iziyle uyuşmuyor/)
    expect(login).not.toBe(hostKey)
    expect([login, hostKey]).not.toContain(failureMessage('PermissionDenied'))
    expect([login, hostKey]).not.toContain(failureMessage('AuthenticationFailed'))
  })

  it('explains area lifecycle refusals in plain language', () => {
    expect(failureMessage('area_has_workspaces')).toBe('Bu depolama alanında çalışma alanı var; önce çalışma alanlarını başka bir alana taşıyın.')
    expect(failureMessage('area_has_pending_move')).toContain('süren bir taşıma')
    expect(failureMessage('area_disabled')).toContain('devre dışı')
    expect(failureMessage('area_not_found')).toContain('bulunamadı')
  })

  it('names an untrusted server certificate instead of showing the raw code, for backups and restores alike', () => {
    for (const scope of [undefined, 'restore' as const]) {
      const message = failureMessage('ServerCertificateUntrusted', scope)
      expect(message).toMatch(/sertifikası doğrulanamadı/)
      expect(message).not.toContain('ServerCertificateUntrusted')
      expect(message).not.toBe(failureMessage('DatabaseUnavailable'))
    }
  })

  it('tells a server that cannot encrypt from a generic configuration failure', () => {
    const message = failureMessage('ServerTlsUnavailable')
    expect(message).toMatch(/şifreli bağlantıyı desteklemiyor/)
    expect(message).not.toBe(failureMessage('InvalidConfiguration'))
  })

  it('looks up a bare failure code in the scope too', () => {
    expect(failureMessage('NotClaimed', 'restore')).toContain('Hedef değiştirilmedi')
  })
})

const unknownSentence = 'Beklenmeyen bir sorun oluştu. Biraz sonra yeniden deneyin; sürerse aşağıdaki kodu destek ekibine iletin.'

describe('failure classes', () => {
  it.each([
    ['DatabaseUnavailable', undefined, 'Bilgisayarı kontrol et'],
    ['agent_unavailable', undefined, 'Bilgisayarı kontrol et'],
    ['OperationTimedOut', undefined, 'Bilgisayarı kontrol et'],
    ['AuthenticationFailed', undefined, 'Bilgileri düzelt'],
    ['StorageAuthenticationFailed', undefined, 'Bilgileri düzelt'],
    ['authentication_failed', undefined, 'Bilgileri düzelt'],
    ['StorageHostKeyMismatch', undefined, 'Bilgileri düzelt'],
    ['QuotaExceeded', undefined, 'Depolamayı yönet'],
    ['StorageInsufficientSpace', undefined, 'Depolamayı yönet'],
    ['quota_exceeded', undefined, 'Depolamayı yönet'],
    ['ScheduleGraceExpired', undefined, 'Şimdi yedekle'],
    ['SqlRestoreFailed', 'restore', 'Yeniden dene'],
    ['TargetInUse', 'restore', 'Yeniden dene'],
  ] as const)('offers the one action of its class for %s', (code, scope, label) => {
    const { actionKind } = describeFailure(code, scope)
    expect(actionKind && actionLabel(actionKind)).toBe(label)
  })

  it('offers no class action for an untrusted server certificate; trusting it is a separate, explicit step', () => {
    expect(describeFailure('ServerCertificateUntrusted').actionKind).toBeUndefined()
  })

  it('keeps the raw code out of the message and in the technical details', () => {
    const { what, action, technical } = describeFailure('StorageAuthenticationFailed')
    for (const part of [what, action]) expect(part ?? '').not.toContain('StorageAuthenticationFailed')
    expect(technical.map(item => item.value)).toEqual(['StorageAuthenticationFailed'])
  })
})

describe('unknown failure code', () => {
  it('falls back to one fixed sentence with the code kept for support, never in the sentence', () => {
    expect(failureMessage('some_new_backend_code')).toBe(unknownSentence)
    const description = describeFailure('some_new_backend_code')
    expect(description.what).toBe(unknownSentence)
    expect(description.technical.map(item => item.value)).toEqual(['some_new_backend_code'])
    expect(errorMessage(new ApiError(409, { error: 'some_new_backend_code' }))).toBe(unknownSentence)
    for (const status of [401, 403, 404, 500]) {
      const error = new ApiError(status, { error: 'some_new_backend_code' })
      expect(errorMessage(error)).toBe(unknownSentence)
      expect(describeError(error).technical.some(item => item.value === 'some_new_backend_code')).toBe(true)
    }
  })

  it('never shows an unsafe code at all', () => {
    expect(describeFailure('<b>x</b>').technical).toEqual([])
  })
})

describe('backend codes that had no mapping', () => {
  const codes = [
    'authentication_failed', 'invalid_configuration', 'folder_is_link', 'storage_share_not_found', 'unsupported_security', 'timeout', 'network_denied', 'network_unavailable', 'secret_unavailable', 'host_key_mismatch', 'insufficient_space',
    'storage_folder_not_found', 'tls_not_offered', 'certificate_untrusted', 'certificate_mismatch', 'tls_session_reuse_required',
    'delivery_not_failed', 'feature_disabled',
    'dns_failed', 'connect_failed', 'no_sender', 'send_failed', 'authentication_none', 'port_not_allowed', 'insecure_authentication', 'incomplete_configuration', 'invalid_recipient', 'public_url_not_configured', 'transport_unavailable', 'insecure_endpoint', 'redirect_not_followed', 'invalid_endpoint', 'secret_missing', 'smtp_auth_failed', 'smtp_rejected', 'smtp_temporary', 'smtp_tls_failed', 'smtp_tls_unavailable', 'smtp_unavailable', 'http_400', 'http_429', 'http_500',
    'credential_unavailable', 'provider_unavailable', 'scan_failed', 'scan_timeout', 'too_many_databases',
    'docker_not_found', 'docker_access_denied', 'docker_timeout', 'docker_failed', 'disabled_by_settings', 'systemd_not_found', 'systemd_not_running', 'systemd_access_denied', 'systemd_failed', 'registry_access_denied', 'registry_failed', 'detector_failed', 'probe_failed', 'no_published_port', 'no_endpoint', 'permission_denied', 'unreachable', 'connection_failed', 'server_certificate_untrusted', 'not_supported',
    'download_unavailable', 'download_already_started', 'download_lease_rejected', 'download_invalid_configuration', 'download_source_missing', 'download_source_inaccessible',
    'download_integrity_mismatch', 'download_agent_unavailable', 'download_cancelled', 'download_internal_error', 'cancelled_by_revocation',
    'storage_target_unknown', 'invalid_location', 'delete_not_supported', 'delete_not_verified',
    'LeaseLost', 'DestinationNotConfigured', 'repair_not_found', 'StorageInsufficientSpace',
    'CapacityUnavailable', 'TargetNotFound', 'ConnectionFailed',
    'protocol_incompatible', 'protocol_missing', 'rate_limited', 'lease_conflict', 'destination_not_authorized', 'destination_unavailable', 'source_unavailable', 'source_inaccessible', 'unsupported_provider', 'attempt_not_terminal',
    'share_not_found', 'share_expired', 'share_revoked', 'already_revoked', 'cannot_shorten', 'duration_exceeded', 'invalid_duration', 'missing_expiry', 'no_downloadable_replica', 'invalid_artifact',
    'invalid_cursor', 'invalid_limit', 'invalid_status', 'invalid_result', 'invalid_tenant', 'invalid_date_range', 'invalid_report_period',
    'too_many_attempts', 'invalid_password', 'current_password_required', 'current_password_incorrect', 'invalid_verification_code', 'security_verification_failed', 'invalid_setup_token', 'totp_already_enrolled', 'password_same_as_current', 'invalid_token', 'email_not_verifiable', 'email_recovery_unavailable', 'last_platform_admin', 'invalid_recovery_key',
    'google_drive_authorization_unavailable', 'forbidden', 'unauthorized', 'retry_not_allowed', 'invalid_run_state', 'invalid_schedule', 'agent_cannot_restore', 'agent_not_active', 'capability_not_supported', 'key_unavailable', 'invalid_lifetime', 'invalid_server_url',
    'permission-denied', 'connection-failed', 'server-unreachable', 'database-in-use', 'rollback-marker-missing', 'unsupported-kind',
  ]

  it.each(codes)('maps %s to a Turkish and an English sentence, not to the unexpected-problem fallback', (code) => {
    const turkish = failureMessage(code)
    changeLanguage('en')
    const english = failureMessage(code)
    changeLanguage('tr')
    for (const text of [turkish, english]) {
      expect(text).not.toMatch(/Beklenmeyen bir sorun|unexpected problem/i)
      expect(text).not.toContain(code)
    }
    expect(english).not.toBe(turkish)
  })

  it('words a repeated delete failure code in the delete scope, not as a plan limit', () => {
    expect(failureMessage('unexpected', 'delete')).not.toBe(failureMessage('unexpected'))
  })
})

describe('storage area refusal codes', () => {
  const codes = ['invalid_path', 'path_not_directory', 'path_not_writable', 'root_taken', 'name_taken', 'path_overlaps', 'mount_mismatch', 'invalid_value', 'required', 'unexpected', 'invalid_request']

  it.each(codes)('gives %s a plain Turkish and English sentence with a next step, without the raw code', async (code) => {
    const turkish = describeError(new ApiError(400, { error: code }), 'storageArea')
    expect(turkish.banner).toBe(false)
    expect(turkish.technical).toEqual([])
    const turkishText = [turkish.what, turkish.action].filter(Boolean).join(' ')
    expect(turkishText).not.toContain(code)
    expect(turkishText.length).toBeGreaterThan(30)

    await changeLanguage('en')
    try {
      const english = describeError(new ApiError(400, { error: code }), 'storageArea')
      const englishText = [english.what, english.action].filter(Boolean).join(' ')
      expect(englishText).not.toBe(turkishText)
      expect(englishText).not.toContain(code)
      expect(englishText.length).toBeGreaterThan(25)
    } finally {
      changeLanguage('tr')
    }
  })
})

describe('error tiers', () => {
  it('maps a known validation error to field errors without a banner', () => {
    const description = describeError(new ApiError(400, { error: 'invalid_request', field: 'name', code: 'invalid_length' }))
    expect(description.banner).toBe(false)
    expect(description.fieldErrors).toEqual({ name: 'Girilen değerin uzunluğu geçersiz.' })
    expect(description.technical).toEqual([])
  })

  it('maps a known conflict to an inline message without technical details', () => {
    const description = describeError(new ApiError(409, { error: 'connection_in_use' }))
    expect(description.banner).toBe(false)
    expect(description.technical).toEqual([])
  })

  it('reserves the banner with a copyable code for 5xx and unknown codes', () => {
    expect(describeError(new ApiError(500)).banner).toBe(true)
    const unknown = describeError(new ApiError(409, { error: 'some_new_backend_code' }))
    expect(unknown.banner).toBe(true)
    expect(unknown.technical.some(item => item.value === 'some_new_backend_code')).toBe(true)
    expect(describeError(new Error('offline')).banner).toBe(true)
  })
})

describe('restore part and chain reasons', () => {
  it.each([
    ['replica-checksum-mismatch', 'Kopyanın içeriği yedekle eşleşmiyor.'],
    ['replica-missing', 'Yedek kopyası depolamada bulunamadı.'],
    ['artifact-key-unavailable', 'Yedeğin şifre çözme anahtarı alınamadı.'],
    ['ReplicaUnavailable', 'Kopya geri yükleme için kullanılamıyor.'],
  ])('maps part failure %s to plain words', (code, expected) => {
    expect(describeFailure(code, 'restore').what).toBe(expected)
  })

  it.each(['log-coverage', 'log-fork', 'differential-base', 'required-member', 'external-full', 'external-log', 'reset-fork'])(
    'explains broken chain %s and the next step', (code) => {
      const description = describeFailure(code)
      expect(description.what).not.toBe(code)
      expect(description.action).toMatch(/Yeni bir tam yedek alın/)
    })
})

describe('delivery failure scope', () => {
  it('keeps shared codes general outside notifications and delivery-specific inside them', () => {
    expect(failureMessage('timeout')).toBe('Zaman aşımına uğradı.')
    expect(failureMessage('timeout', 'delivery')).toBe('Bildirim gönderimi zaman aşımına uğradı. Biraz sonra yeniden deneyin.')
    expect(failureMessage('unreachable')).toBe('Sunucuya bağlanılamadı.')
    expect(failureMessage('unreachable', 'delivery')).toBe('Bildirim sunucusuna ulaşılamadı. Adresi ve ağı kontrol edin.')
    expect(failureMessage('hourly_cap')).toBe('Saatlik bildirim sınırı aşıldığı için bu bildirim gönderilmedi.')
  })
})

describe('fileBrowse failure scope', () => {
  it.each([
    ['already_exists', 'Bu adda bir klasör zaten var.', 'A folder with this name already exists.'],
    ['invalid_path', 'Yalnızca klasör adı girin; yol ayırıcı karakter kullanılamaz.', 'Enter only a folder name; path separators are not allowed.'],
    ['permission_denied', 'Bu konumda klasör oluşturma izni yok.', 'No permission to create a folder in this location.'],
    ['timeout', 'Klasör oluşturulamadı. Bilgisayarın çevrimiçi olduğundan emin olun.', 'Could not create the folder. Make sure the computer is online.'],
    ['unavailable', 'Klasör oluşturulamadı. Bilgisayarın çevrimiçi olduğundan emin olun.', 'Could not create the folder. Make sure the computer is online.'],
    ['source_gone', 'Disk veya kaynak artık yok. Bilgisayarı kontrol edin.', 'The disk or source is gone. Check the computer.'],
    ['folder_gone', 'Klasör artık yok. Bilgisayardaki klasörü kontrol edin.', 'The folder is gone. Check the folder on the computer.'],
    ['invalid_name', 'Klasör adı en fazla 255 bayt olabilir; yol ayırıcı, kontrol karakteri veya sondaki nokta/boşluk kullanılamaz.', 'Folder name must be at most 255 bytes, with no path separators, control characters, or trailing dot/space.'],
    ['capability_missing', 'Bu bilgisayardaki yedekleme programı klasör oluşturmayı desteklemiyor. Programı güncelleyin.', 'The backup program on this computer does not support creating folders. Update it.'],
  ])('maps %s to a plain Turkish and English sentence', async (code, turkish, english) => {
    expect(failureMessage(code, 'fileBrowse')).toBe(turkish)
    await changeLanguage('en')
    try { expect(failureMessage(code, 'fileBrowse')).toBe(english) } finally { changeLanguage('tr') }
  })
})

describe('file backup and restore failure messages', () => {
  it.each([
    ['FolderIsLink', 'Klasör bir bağlantı; gerçek klasörü girin.', 'The folder is a link; enter the real folder.'],
    ['FileAccessDenied', 'Yedeklenecek bir dosya veya klasör izin eksikliği nedeniyle okunamadı.', 'A file or folder to back up could not be read because of missing permissions.'],
    ['FileLocked', 'Yedeklenecek bir dosya başka bir program tarafından kullanıldığı için okunamadı.', 'A file to back up could not be read because another program is using it.'],
    ['FileBackupFailed', 'Dosya yedekleme işlemi tamamlanamadı.', 'The file backup could not be completed.'],
    ['StagingDiskFull', 'Yedekleme bilgisayarının geçici klasöründe yer kalmadı.', "There is no space left in the backup computer's temporary folder."],
  ])('maps backup code %s in Turkish and English', (code, expectedTr, expectedEn) => {
    expect(failureMessage(code)).toBe(expectedTr)
    changeLanguage('en')
    try {
      expect(failureMessage(code)).toBe(expectedEn)
    } finally {
      changeLanguage('tr')
    }
  })

  it('uses file-backup wording for StagingInvalid without mentioning SQL Server and keeps database wording unscoped', () => {
    const fileTr = failureMessage('StagingInvalid', 'fileBackup')
    expect(fileTr).toBe('Yedekleme programının geçici klasörüne yazılamadı.')
    expect(fileTr).not.toMatch(/SQL Server/i)
    expect(failureMessage('StagingInvalid')).toMatch(/SQL Server/i)
    changeLanguage('en')
    try {
      const fileEn = failureMessage('StagingInvalid', 'fileBackup')
      expect(fileEn).toBe("Could not write to the backup program's temporary folder.")
      expect(fileEn).not.toMatch(/SQL Server/i)
    } finally {
      changeLanguage('tr')
    }
  })

  it('provides actionable permission guidance for FileAccessDenied and FileTargetNotWritable in Turkish and English', () => {
    expect(describeFailure('FileAccessDenied').action).toBe('Yedekleme bilgisayarında bu dosya veya klasörün okuma izinlerini kontrol edin.')
    expect(describeFailure('FileTargetNotWritable', 'restore').action).toBe('Yedekleme bilgisayarında hedef klasörün yazma izinlerini kontrol edin veya farklı bir konum seçin.')
    expect(describeFailure('file-target-not-writable', 'restore').action).toBe('Yedekleme bilgisayarında hedef klasörün yazma izinlerini kontrol edin veya farklı bir konum seçin.')
    changeLanguage('en')
    try {
      expect(describeFailure('FileAccessDenied').action).toBe('Check the read permissions of this file or folder on the backup computer.')
      expect(describeFailure('FileTargetNotWritable', 'restore').action).toBe('Check the write permissions of the target folder on the backup computer or choose another location.')
      expect(describeFailure('file-target-not-writable', 'restore').action).toBe('Check the write permissions of the target folder on the backup computer or choose another location.')
    } finally {
      changeLanguage('tr')
    }
  })

  it.each([
    ['FileTargetNotWritable', 'Hedef klasöre veya dosyalara yazma izni yok.', 'There is no permission to write to the target folder or files.'],
    ['file-target-not-writable', 'Hedef klasöre veya dosyalara yazma izni yok.', 'There is no permission to write to the target folder or files.'],
    ['FileLocked', 'Hedef dosya başka bir program tarafından kullanıldığı için yazılamadı.', 'The target file could not be written because another program is using it.'],
    ['file-locked', 'Hedef dosya başka bir program tarafından kullanıldığı için yazılamadı.', 'The target file could not be written because another program is using it.'],
    ['FileDiskFull', 'Hedef diskte dosya geri yükleme için yeterli boş alan yok.', 'There is not enough free disk space on the target drive to restore the files.'],
    ['file-disk-full', 'Hedef diskte dosya geri yükleme için yeterli boş alan yok.', 'There is not enough free disk space on the target drive to restore the files.'],
    ['FileTargetExists', 'Hedefte aynı adda dosya zaten var; mevcut dosyaların üzerine yazma kapalı.', 'A file with the same name already exists at the target, and overwriting existing files is turned off.'],
    ['file-target-exists', 'Hedefte aynı adda dosya zaten var; mevcut dosyaların üzerine yazma kapalı.', 'A file with the same name already exists at the target, and overwriting existing files is turned off.'],
    ['FileRestoreFailed', 'Dosya geri yükleme işlemi tamamlanamadı.', 'The file restore could not be completed.'],
    ['file-restore-failed', 'Dosya geri yükleme işlemi tamamlanamadı.', 'The file restore could not be completed.'],
    ['permission-denied', 'Yedekleme bilgisayarının veritabanı girişinin bu işlem için izni yok.', "The agent's database login is not allowed to perform this operation."],
  ])('maps restore code %s in Turkish and English', (code, expectedTr, expectedEn) => {
    expect(failureMessage(code, 'restore')).toBe(expectedTr)
    changeLanguage('en')
    try {
      expect(failureMessage(code, 'restore')).toBe(expectedEn)
    } finally {
      changeLanguage('tr')
    }
  })
})

describe('fileBrowse failure scope', () => {
  it.each([
    ['already_exists', 'Bu adda bir klasör zaten var.', 'A folder with this name already exists.'],
    ['invalid_path', 'Yalnızca klasör adı girin; yol ayırıcı karakter kullanılamaz.', 'Enter only a folder name; path separators are not allowed.'],
    ['permission_denied', 'Bu konumda klasör oluşturma izni yok.', 'No permission to create a folder in this location.'],
    ['timeout', 'Klasör oluşturulamadı. Bilgisayarın çevrimiçi olduğundan emin olun.', 'Could not create the folder. Make sure the computer is online.'],
    ['unavailable', 'Klasör oluşturulamadı. Bilgisayarın çevrimiçi olduğundan emin olun.', 'Could not create the folder. Make sure the computer is online.'],
    ['source_gone', 'Disk veya kaynak artık yok. Bilgisayarı kontrol edin.', 'The disk or source is gone. Check the computer.'],
    ['folder_gone', 'Klasör artık yok. Bilgisayardaki klasörü kontrol edin.', 'The folder is gone. Check the folder on the computer.'],
    ['invalid_name', 'Klasör adı en fazla 255 bayt olabilir; yol ayırıcı, kontrol karakteri veya sondaki nokta/boşluk kullanılamaz.', 'Folder name must be at most 255 bytes, with no path separators, control characters, or trailing dot/space.'],
    ['capability_missing', 'Bu bilgisayardaki yedekleme programı klasör oluşturmayı desteklemiyor. Programı güncelleyin.', 'The backup program on this computer does not support creating folders. Update it.'],
  ])('maps %s to a plain Turkish and English sentence', async (code, turkish, english) => {
    expect(failureMessage(code, 'fileBrowse')).toBe(turkish)
    await changeLanguage('en')
    try { expect(failureMessage(code, 'fileBrowse')).toBe(english) } finally { changeLanguage('tr') }
  })
})
