import type { ReactNode } from 'react'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { tx, useLanguage } from '@/lib/i18n'
import { usePlanAccess, type PlanAccess } from './plan-access'

export function PlanAccessNotice({ access }: { access: PlanAccess }) {
  useLanguage()
  if (access.status === 'loading') return <Notice title={tx('Plan bilgisi yükleniyor')}>{tx('Plan durumu alınana kadar yeni yedekleme başlatılamaz.')}</Notice>
  if (access.status === 'error') return <ErrorNotice title={tx('Plan bilgisi alınamadı')} error={access.error} onRetry={access.retry} />
  if (access.status === 'missing') return <Notice tone="warning" title={tx('Bu çalışma alanına plan atanmadı')}>{tx('Yeni yedekleme işi oluşturmak ve yedek çalıştırmak için bir plan gerekir. Mevcut yedeklerinizi görüntüleyebilir ve geri yükleyebilirsiniz.')}</Notice>
  return null
}

export function PlanGate({ children }: { children: ReactNode }) {
  const access = usePlanAccess()
  return access.status === 'ready' ? <>{children}</> : <PlanAccessNotice access={access} />
}
