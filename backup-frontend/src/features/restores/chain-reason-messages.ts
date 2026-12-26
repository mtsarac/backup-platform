import { tx } from '@/lib/i18n'

const messages: Record<string, string> = {
  get 'source-time-zone-unknown'() { return tx("Bu yedek için kaynak sunucunun saat dilimi bilinmiyor, bu yüzden belirli bir zamana dönülemez. En son noktaya dönün ya da yeni bir tam yedek alın.") },
  get 'bulk-logged'() { return tx('Bu aralıkta toplu veri yüklemesi yapılmış; yalnızca aralığın sonuna dönülebilir.') },
  get 'future'() { return tx('Seçilen zaman gelecekte; geri yüklenecek bir yedek yok.') },
  get 'before-coverage'() { return tx('Seçilen zaman yedeklerin kapsadığı aralıktan önce.') },
  get 'after-coverage'() { return tx('Seçilen zaman yedeklerin kapsadığı aralıktan sonra.') },
  get 'between-coverage'() { return tx('Seçilen zaman iki yedek aralığının arasında kalıyor; bu saatte geri yüklenebilir bir an yok.') },
  get 'no-restorable-path'() { return tx('Bu iş için geri yüklenebilir bir yedek zinciri yok.') },
  get 'missing-part'() { return tx('Geri yükleme için gereken yedek dosyalarından biri bulunamadı.') },
  get 'unverified-part'() { return tx('Geri yükleme için gereken yedek dosyalarından biri doğrulanmamış.') },
  get 'out-of-order-part'() { return tx('Yedek dosyaları sırayla birleştirilemiyor.') },
  get 'target-version-mismatch'() { return tx('Hedef sunucu sürümü bu yedekleri geri yüklemeye uygun değil.') },
  get 'recovery-model-disallowed'() { return tx('Kurtarma modeli bu geri yüklemeye izin vermiyor.') },
  get 'member-removed'() { return tx('Kontrolden sonra bir yedek dosyası kaldırıldı.') },
  get 'member-unverified'() { return tx('Kontrolden sonra bir yedek dosyasının doğrulaması bozuldu.') },
  get 'newer-log'() { return tx('Kontrolden sonra yeni bir işlem günlüğü yedeği eklendi.') },
  get 'path-removed'() { return tx('Seçilen geri yükleme yolu artık kullanılamıyor.') },
  get 'plan_changed'() { return tx('Kontrolden sonra geri yükleme planı değişti. Yeni planı inceleyip yeniden onaylayın.') },
}

export function chainReasonText(reason: string | null | undefined): string | undefined {
  return reason && Object.hasOwn(messages, reason) ? messages[reason] : undefined
}
