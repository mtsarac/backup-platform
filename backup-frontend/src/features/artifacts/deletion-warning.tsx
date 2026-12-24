import { useEffect, useRef } from 'react'
import { Notice } from '@/components/ui/notice'
import { tx, useLanguage } from '@/lib/i18n'
import type { DeletionCheck } from './types'

export function DeletionWarning({ checking, check, refused }: { checking: boolean; check?: DeletionCheck; refused: boolean }) {
  useLanguage()
  const warningRef = useRef<HTMLDivElement>(null)
  useEffect(() => {
    if (refused && !checking) warningRef.current?.focus()
  }, [refused, checking, check?.warning])
  if (checking) return <p role="status" className="text-sm text-muted-foreground">{tx('Diğer yedekler kontrol ediliyor…')}</p>
  if (!check?.warning) return null
  const last = check.warning === 'last_backup'
  const lastTitle = check.reason === 'download_only' ? tx('Bu, son yedek') : tx('Bu, geri yüklenebilir son yedek')
  return <div ref={warningRef} tabIndex={-1} className="rounded-lg outline-none focus-visible:ring-3 focus-visible:ring-ring/50">
    <Notice tone="warning" role="alert" title={last ? lastTitle : tx('Diğer yedeklerin yerinde olduğu şu an doğrulanamıyor')}>
      {refused && <p className="font-medium">{tx('Silinmedi: siz bu pencereyi açtıktan sonra durum değişti. Uyarıyı okuyup yeniden onaylayın.')}</p>}
      {last ? <p>{tx('Silerseniz bir sonraki yedek çalışana kadar bu işte geri yüklenecek bir yedek kalmaz.')}</p>
        : <p>{check.reason === 'agent_offline' ? tx('Yedekleme bilgisayarı çevrimdışı.') : tx('Depolama alanından doğrulama alınamıyor.')}{' '}{tx('Diğer yedekler kullanılamıyorsa, bu silme sonrası bir sonraki yedek çalışana kadar geri yüklenecek bir yedek kalmaz.')}</p>}
    </Notice>
  </div>
}
