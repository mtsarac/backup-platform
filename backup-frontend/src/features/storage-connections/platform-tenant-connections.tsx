import { tx, useLanguage } from '@/lib/i18n'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { useState } from 'react'
import { Plus } from 'lucide-react'
import { AccessDenied } from '@/components/auth/access-denied'
import { Button } from '@/components/ui/button'
import { Section } from '@/components/ui/section'
import { isForbidden } from '@/lib/api/client'
import { platformOnlyMessage } from '@/lib/api/failure-messages'
import { CreateManagedTargetDialog } from './create-dialogs'
import { usePlatformConnectionOps, usePlatformProviders, usePlatformTenantConnections } from './hooks'
import { PlatformConnectionTable } from './platform-connection-table'

export function PlatformTenantConnections({ tenantId, tenantName, editable: allowed = true }: { tenantId: string; tenantName: string; editable?: boolean }) {
  useLanguage()
  const large = useLargeScreen()
  const editable = allowed && large
  const connections = usePlatformTenantConnections(tenantId)
  const providers = usePlatformProviders()
  const ops = usePlatformConnectionOps()
  const [adding, setAdding] = useState(false)
  return <Section card flush title={tx("Depolama bağlantıları")} description={tx("Tenant'ın backup hedefleri. Devre dışı bırakmak yalnızca yeni backup'ları engeller; mevcut Replica'lar silinmez.")}
    actions={editable && <Button variant="outline" size="sm" onClick={() => setAdding(true)}><Plus className="size-3.5" aria-hidden="true" />{tx("Managed target ekle")}</Button>}>
    {isForbidden(connections.error)
      ? <AccessDenied what={platformOnlyMessage()} />
      : <PlatformConnectionTable rows={connections.data?.items ?? []} providers={providers.data?.items ?? []} ops={ops} showTenant={false} isPending={connections.isPending} error={connections.error} onRetry={() => void connections.refetch()} emptyMessage={tx("Bu tenant için depolama bağlantısı yok.")} />}
    {adding && <CreateManagedTargetDialog tenant={{ tenantId, name: tenantName }} onClose={() => setAdding(false)} />}
  </Section>
}
