import { tx, useLanguage } from '@/lib/i18n'
import { useState } from 'react'
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { QueryState } from '@/components/data/query-state'
import { RelativeTime } from '@/components/data/relative-time'
import { KeyRound } from 'lucide-react'
import { DataList, type Column } from '@/components/data/data-list'
import { Button } from '@/components/ui/button'
import { DesktopNotice, ErrorNotice } from '@/components/ui/notice'
import { PageHeader } from '@/components/ui/page-header'
import { Section } from '@/components/ui/section'
import { AgentsTabs } from '@/features/agents/agents-tabs'
import { useTenant } from '@/features/tenancy/use-tenant'
import { agentQueryKeys, useEnrollmentPolicy, useEnrollmentTokens } from '@/features/agents/hooks'
import { revokeEnrollmentToken, setEnrollmentPolicy } from '@/features/agents/api'
import type { EnrollmentToken } from '@/features/agents/types'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { AddAgentDialog } from '@/features/agents/add-agent-dialog'
import { formatDateTime } from '@/lib/format'
import { actionName } from '@/lib/accessible-name'
import { useLargeScreen } from '@/hooks/use-large-screen'

export function AgentRegisterPage() {
  const { tenantId } = useTenant()
  useLanguage()
  return <EnrollmentContent key={tenantId} tenantId={tenantId} />
}

function EnrollmentContent({ tenantId }: { tenantId: string }) {
  useLanguage()
  const policy = useEnrollmentPolicy(tenantId, true)
  const tokens = useEnrollmentTokens(tenantId, true)
  const large = useLargeScreen()
  const client = useQueryClient()
  const [createOpen, setCreateOpen] = useState(false)
  const [selected, setSelected] = useState<EnrollmentToken | null>(null)
  const changePolicy = useMutation({ mutationFn: (enabled: boolean) => setEnrollmentPolicy(tenantId, enabled), onSuccess: async () => {
    setCreateOpen(false)
    await Promise.all([
      client.invalidateQueries({ queryKey: agentQueryKeys.policy(tenantId) }),
      client.invalidateQueries({ queryKey: ['tenant', tenantId, 'dashboard'] }),
    ])
  } })
  const revoke = useMutation({ mutationFn: (tokenId: string) => revokeEnrollmentToken(tenantId, tokenId), onSuccess: async () => {
    setSelected(null)
    await Promise.all([
      client.invalidateQueries({ queryKey: agentQueryKeys.tokens(tenantId) }),
      client.invalidateQueries({ queryKey: ['tenant', tenantId, 'dashboard'] }),
    ])
  } })
  const columns: Column<EnrollmentToken>[] = [
    { key: 'createdAt', header: tx('Oluşturuldu'), render: (token) => <RelativeTime value={token.createdAt} /> },
    { key: 'expiresAt', header: tx('Süresi dolacak'), render: (token) => <RelativeTime value={token.expiresAt} /> },
    { key: 'actions', card: 'actions', header: tx('İşlemler'), render: (token) => large ? <Button variant="destructive" aria-label={actionName(tx("İptal et"), tx("{0} tarihinde oluşturulan kayıt anahtarı", { "0": formatDateTime(token.createdAt, tx('Henüz bildirilmedi')) }))} onClick={() => { revoke.reset(); setSelected(token) }}>{tx("İptal et")}</Button> : null },
  ]
  return <div className="space-y-6">
    <PageHeader title={tx("Yeni bilgisayar kaydı")} />
    <AgentsTabs />
    <QueryState isPending={policy.isPending} error={policy.error}>
      {policy.data && <Section title={tx("Yeni bilgisayar kayıtları")} description={policy.data.enabled ? tx('Yeni yedekleme bilgisayarı eklenebilir.') : tx('Yeni yedekleme bilgisayarı eklenemez.')} actions={large ? <Button role="switch" aria-checked={policy.data.enabled} aria-label={tx("Yeni bilgisayar kayıtlarına izin ver")} variant="outline" disabled={changePolicy.isPending} onClick={() => changePolicy.mutate(!policy.data!.enabled)}>{changePolicy.isPending ? tx('Kaydediliyor…') : policy.data.enabled ? tx('Kaydı kapat') : tx('Kaydı aç')}</Button> : undefined}>
        {large ? <p className="text-sm text-muted-foreground">{tx("Kaydı kapatmak mevcut yedekleme bilgisayarlarını iptal etmez; yalnızca yeni eklemeleri engeller.")}</p> : <>
          <p className="text-sm text-foreground">{tx("Yeni bilgisayar kayıtları")}: {policy.data.enabled ? tx('Açık') : tx('Kapalı')}</p>
          <DesktopNotice className="mt-3" />
        </>}
        {changePolicy.error && <ErrorNotice className="mt-3" error={changePolicy.error} />}
      </Section>}
    </QueryState>
    <Section title={tx("Bekleyen kayıt anahtarları")} description={tx("Anahtarın değeri güvenlik nedeniyle gösterilmez. Süresi dolan, kullanılan veya iptal edilen anahtarlar listelenmez.")} flush actions={large ? <Button disabled={!policy.data?.enabled || Boolean(policy.error) || changePolicy.isPending} onClick={() => setCreateOpen(true)}>{tx("Yedekleme bilgisayarı ekle")}</Button> : undefined}>
      <QueryState isPending={tokens.isPending} error={tokens.error}><DataList rows={tokens.data ?? []} columns={columns} keyExtractor={(token) => token.tokenId} emptyIcon={KeyRound} emptyMessage={tx("Bekleyen kayıt anahtarı yok.")} className="rounded-none border-0" /></QueryState>
    </Section>
    {large && createOpen && policy.data?.enabled && !changePolicy.isPending && <AddAgentDialog tenantId={tenantId} onClose={() => setCreateOpen(false)} />}
    <ConfirmDialog destructive open={Boolean(selected)} onClose={() => setSelected(null)} title={tx("Kayıt anahtarı iptal edilsin mi?")}
      consequence={{
        what: tx("Bu anahtar yeni bilgisayar kaydı için kullanılamaz."),
        who: tx("Yalnızca bu anahtarla henüz kaydolmamış bilgisayarlar etkilenir; mevcut yedekleme bilgisayarları etkilenmez."),
        reversible: tx("Hayır. Yeni bir kayıt anahtarı oluşturmanız gerekir."),
      }}
      confirmLabel={tx("İptali onayla")} pending={revoke.isPending} error={revoke.error} onConfirm={() => { if (selected) revoke.mutate(selected.tokenId) }} />
  </div>
}
