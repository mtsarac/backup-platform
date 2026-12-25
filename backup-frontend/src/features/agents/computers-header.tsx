import { useState } from 'react'
import { tx, useLanguage } from '@/lib/i18n'
import { Button } from '@/components/ui/button'
import { PageHeader } from '@/components/ui/page-header'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { AddAgentDialog } from './add-agent-dialog'
import { AgentsTabs } from './agents-tabs'

export function ComputersHeader({ tenantId, addDisabled = false }: { tenantId: string; addDisabled?: boolean }) {
  useLanguage()
  const large = useLargeScreen()
  const [adding, setAdding] = useState(false)
  return <>
    <PageHeader title={tx("Bilgisayarlar")} description={tx("Veritabanı yedeklerini alan bilgisayarlar ve açık olup olmadıkları.")}
      actions={large ? <Button disabled={addDisabled} onClick={() => setAdding(true)}>{tx("Yedekleme bilgisayarı ekle")}</Button> : null}
      tabs={<AgentsTabs />} />
    {adding && !addDisabled && <AddAgentDialog key={tenantId} tenantId={tenantId} onClose={() => setAdding(false)} />}
  </>
}
