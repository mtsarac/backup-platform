import { tx, useLanguage } from '@/lib/i18n'
import { useState } from 'react'
import { MoreHorizontal } from 'lucide-react'
import { AccessDenied } from '@/components/auth/access-denied'
import type { Column } from '@/components/data/data-list'
import { DataTable } from '@/components/data/data-table'
import { RelativeTime } from '@/components/data/relative-time'
import { Button } from '@/components/ui/button'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuTrigger } from '@/components/ui/dropdown-menu'
import { Notice } from '@/components/ui/notice'
import { Section } from '@/components/ui/section'
import { StatusBadge } from '@/components/ui/status-badge'
import { TechnicalDetails } from '@/components/ui/technical-details'
import { compareDate, compareNumber } from '@/features/lists/compare'
import { useClientList } from '@/features/lists/use-client-list'
import { sortProps, useListState } from '@/features/lists/use-list-state'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { actionName } from '@/lib/accessible-name'
import { isForbidden } from '@/lib/api/client'
import { platformOnlyMessage } from '@/lib/api/failure-messages'
import { formatDateTime } from '@/lib/format'
import { useWrapKeyActions, useWrapKeys } from './hooks'
import type { WrapKey } from './types'

const listConfig = { sort: { first: { created: 'desc' }, default: { key: 'created', dir: 'desc' } }, paramPrefix: 'keys-' } as const
const comparators = { created: (a: WrapKey, b: WrapKey) => compareDate(a.createdAt, b.createdAt) }

function keyLabel(key: WrapKey) {
  return key.state === 'Active' ? tx('Etkin anahtar') : key.state === 'Retired' ? tx('Kullanımdan kaldırılmış anahtar') : tx('Önceki anahtar')
}

export function WrapKeysSection({ tenantId, tenantName, editable = true }: { tenantId: string; tenantName: string; editable?: boolean }) {
  useLanguage()
  const large = useLargeScreen()
  const canEdit = editable && large
  const keys = useWrapKeys(tenantId)
  const { rotate, retire } = useWrapKeyActions(tenantId)
  const [rotating, setRotating] = useState(false)
  const [retiring, setRetiring] = useState<WrapKey | null>(null)
  const state = useListState(listConfig)
  const list = useClientList(keys.data?.items ?? [], state, { comparators, tieBreak: (a, b) => compareNumber(b.version, a.version) })
  const columns: Column<WrapKey>[] = [
    { key: 'name', card: 'title', header: tx('Anahtar'), render: key => <span className="font-medium">{keyLabel(key)}</span> },
    { key: 'state', card: 'status', header: tx('Durum'), render: key => <StatusBadge domain="wrapKey" status={key.state} /> },
    { key: 'created', header: tx('Oluşturulma'), sortable: true, render: key => <RelativeTime value={key.createdAt} /> },
    { key: 'artifacts', header: tx('Korunan yedek sayısı'), render: key => <span className="tabular-nums">{key.artifactCount}</span> },
    { key: 'technical', header: tx('Teknik ayrıntılar'), selfLabeled: true, wrap: true, render: key => <TechnicalDetails items={[
      { label: tx('Anahtar kimliği'), value: key.keyId },
      { label: tx('Sürüm'), value: String(key.version) },
      { label: tx('Ham durum'), value: key.state },
      { label: tx('Oluşturulma zamanı'), value: formatDateTime(key.createdAt) },
    ]} /> },
    ...(canEdit ? [{ key: 'actions', card: 'actions' as const, header: tx('İşlemler'), render: (key: WrapKey) => key.state === 'Active'
      ? <span className="text-sm text-muted-foreground">{tx('Etkin anahtar önce döndürülmelidir.')}</span>
      : key.state === 'Retired'
        ? <span className="text-muted-foreground">-</span>
        : <DropdownMenu>
            <DropdownMenuTrigger render={<Button size="icon" variant="ghost" aria-label={actionName(tx('İşlemler'), keyLabel(key))} />}>
              <MoreHorizontal aria-hidden="true" className="size-4" />
            </DropdownMenuTrigger>
            <DropdownMenuContent>
              <DropdownMenuItem variant="destructive" onClick={() => { retire.reset(); setRetiring(key) }}>{tx("Emekli et")}</DropdownMenuItem>
            </DropdownMenuContent>
          </DropdownMenu> }] : []),
  ]
  return <Section title={tx("Şifreleme anahtarları")} description={tx("Anahtarı döndürmek yeni yedeklerde yeni bir anahtar kullanılmasını sağlar. Eski yedekler önceki anahtarla açılmaya devam eder.")}
    actions={canEdit && <Button onClick={() => { rotate.reset(); setRotating(true) }}>{tx("Anahtarı döndür")}</Button>}>
    {isForbidden(keys.error)
      ? <AccessDenied what={platformOnlyMessage()} />
      : keys.data && keys.data.items.length === 0
        ? <Notice tone="info">{tx("Bu tenant henüz şifreli yedek almadı; ilk şifreli çalıştırmada etkin bir anahtar oluşturulur.")}</Notice>
        : <DataTable caption={tx("Şifreleme anahtarları")} rows={list.rows} sort={sortProps(state)} columns={columns} keyExtractor={key => String(key.version)} isPending={keys.isPending} error={keys.error} onRetry={() => void keys.refetch()} emptyMessage={tx("Henüz şifreleme anahtarı yok.")} />}
    <ConfirmDialog open={rotating} onClose={() => setRotating(false)} title={tx("Anahtar döndürülsün mü?")}
      consequence={{
        what: tx("“{0}” için yeni bir anahtar sürümü etkin olur; şu anki anahtar yalnızca çözme için kalır.", { "0": tenantName }),
        who: tx("Bundan sonra alınacak şifreli yedekler yeni anahtarı kullanır; eski yedekler değişmez ve okunmaya devam eder."),
        reversible: tx("Hayır. Yeni anahtar sürümü silinemez; ancak eski dosyalarınız etkilenmez."),
      }}
      confirmLabel={tx("Döndür")} pending={rotate.isPending} error={rotate.error}
      onConfirm={() => rotate.mutate(undefined, { onSuccess: () => setRotating(false) })} />
    <ConfirmDialog open={Boolean(retiring)} onClose={() => setRetiring(null)} name={tenantName} title={tx("Anahtar emekli edilsin mi?")}
      consequence={{
        what: retiring && <div className="space-y-3">
          <p>{tx("{0} yedek artık uygulamada açılamaz. Bu dosyalar yalnızca kurtarma özel anahtarıyla çevrimdışı çözülebilir; bu anahtar yoksa erişim kaybolur.", { "0": retiring.artifactCount })}</p>
          <TechnicalDetails items={[
            { label: tx('Anahtar kimliği'), value: retiring.keyId },
            { label: tx('Sürüm'), value: String(retiring.version) },
          ]} />
        </div>,
        who: tx("Bu anahtarla şifrelenmiş yedekleri olan tüm işler ve geri yüklemeler etkilenir."),
        reversible: tx("Hayır. Emekli edilen anahtar yeniden etkinleştirilemez."),
      }}
      confirmLabel={tx("Emekli et")} pending={retire.isPending} error={retire.error}
      confirmDisabled={!retiring || retiring.state !== 'DecryptOnly'}
      onConfirm={() => { if (retiring?.state === 'DecryptOnly') retire.mutate(retiring.version, { onSuccess: () => setRetiring(null) }) }} />
  </Section>
}
