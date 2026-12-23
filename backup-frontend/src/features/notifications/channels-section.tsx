import { tx, useLanguage } from '@/lib/i18n'
import { useState } from 'react'
import { DropdownMenuItem } from '@/components/ui/dropdown-menu'
import { Button } from '@/components/ui/button'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { Section } from '@/components/ui/section'
import { StatusBadge } from '@/components/ui/status-badge'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { DataTable } from '@/components/data/data-table'
import type { Column } from '@/components/data/data-list'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { AddChannelDialog, EditChannelDialog } from './channel-dialogs'
import { useClearChannelSecret, useDeleteChannel, useNotificationChannels, useSetChannelEnabled, useTestChannel } from './hooks'
import { authenticationLabels, kindLabels } from './labels'
import type { NotificationChannel } from './types'
import { formatDateTime, formatRelativeTime } from '@/lib/format'
import { useClientTable } from '@/features/lists/use-client-table'
type Dialog = 'edit' | 'clearSecret' | 'delete'

const usesSecret = (channel: NotificationChannel) => channel.kind === 'webhook' && channel.authentication !== 'none'
const unconfirmed = (channel: NotificationChannel) => channel.kind === 'email' && channel.recipientVerified === false

function ChannelDialogs({ channel, dialog, onClose }: { channel: NotificationChannel; dialog: Dialog; onClose: () => void }) {
  useLanguage()
  const clearSecret = useClearChannelSecret()
  const remove = useDeleteChannel()
  return <>
    {dialog === 'edit' && <EditChannelDialog channel={channel} onClose={onClose} />}
    <ConfirmDialog destructive open={dialog === 'clearSecret'} onClose={onClose} title={tx("“{0}” secret’ı temizlensin mi?", { "0": channel.name })} confirmLabel={tx("Secret’ı temizle")}
      consequence={{
        what: tx("Kayıtlı gizli değer silinir; yeniden ayarlanana kadar bu kanala yapılan gönderimler başarısız olur."),
        who: tx("Bu kanalı kullanan tüm bildirimler etkilenir."),
        reversible: tx("Evet. Yeni bir değer ayarlayarak yeniden çalıştırabilirsiniz; eski değer geri gelmez."),
      }}
      pending={clearSecret.isPending} error={clearSecret.error}
      onConfirm={() => clearSecret.mutate(channel.id, { onSuccess: onClose })} />
    <ConfirmDialog open={dialog === 'delete'} name={channel.name} destructive onClose={onClose} title={tx("“{0}” silinsin mi?", { "0": channel.name })} confirmLabel={tx("Kanalı sil")}
      consequence={{
        what: tx("Kanal silinir ve bu kanala bildirim gönderilmez. Gönderim geçmişi korunur."),
        who: tx("Bu kanalı kullanan tüm bildirimler etkilenir."),
        reversible: tx("Hayır. Kanalı yeniden eklemeniz gerekir."),
      }}
      pending={remove.isPending} error={remove.error}
      onConfirm={() => remove.mutate(channel.id, { onSuccess: onClose })} />
  </>
}

export function ChannelsSection() {
  useLanguage()
  const large = useLargeScreen()
  const channels = useNotificationChannels()
  const toggle = useSetChannelEnabled()
  const test = useTestChannel()
  const [adding, setAdding] = useState(false)
  const [target, setTarget] = useState<{ channel: NotificationChannel; dialog: Dialog } | null>(null)
  const items = channels.data?.items ?? []
  const tested = items.find(channel => channel.id === test.variables)
  const addButton = large ? <Button variant="outline" onClick={() => setAdding(true)}>{tx("Kanal ekle")}</Button> : undefined

  const [enabledFilter, setEnabledFilter] = useState('')
  const filteredItems = enabledFilter ? items.filter(channel => enabledFilter === 'enabled' ? channel.enabled : !channel.enabled) : items
  const table = useClientTable<NotificationChannel, 'name' | 'status' | 'lastDelivery'>({
    rows: filteredItems,
    searchText: channel => `${channel.name} ${channel.targetDisplay} ${kindLabels[channel.kind]}`,
    sortValue: (channel, key) => key === 'name' ? channel.name : key === 'status' ? (channel.enabled ? 'Active' : 'Disabled') : channel.lastDelivery?.at ?? null,
    first: { name: 'asc', status: 'asc', lastDelivery: 'desc' },
    defaultSort: { key: 'name', dir: 'asc' },
  })
  const columns: Column<NotificationChannel>[] = [
    {
      key: 'name', header: tx('Kanal'), card: 'title', sortable: true,
      render: channel => <><span className="block font-medium">{channel.name}</span><span className="block truncate text-sm text-muted-foreground" title={channel.targetDisplay}>{kindLabels[channel.kind]} · {channel.targetDisplay}</span></>,
    },
    {
      key: 'status', header: tx('Durum'), card: 'status', sortable: true,
      render: channel => <span className="flex flex-wrap gap-1">
        <StatusBadge status={channel.enabled ? 'Active' : 'Disabled'} />
        {channel.kind === 'email' && <StatusBadge variant={channel.recipientVerified ? 'success' : 'warning'}>{channel.recipientVerified ? tx('Adres onaylandı') : tx('Adres onayı bekleniyor')}</StatusBadge>}
      </span>,
    },
    {
      key: 'lastDelivery', header: tx('Son gönderim'), sortable: true,
      render: channel => channel.lastDelivery
        ? <span className="flex flex-wrap items-center gap-2"><StatusBadge domain="delivery" status={channel.lastDelivery.status} /><time dateTime={channel.lastDelivery.at} title={formatDateTime(channel.lastDelivery.at)}>{formatRelativeTime(channel.lastDelivery.at)}</time></span>
        : tx('Henüz gönderim yok'),
    },
  ]

  return <Section card flush title={tx("Kanallar")} description={tx("Bildirimlerin gönderileceği adresler. Hedefler güvenlik için yalnızca kısaltılmış biçimde gösterilir.")}>
    <div className="space-y-4">
      {toggle.error && <ErrorNotice error={toggle.error} />}
      {test.error && <ErrorNotice error={test.error} />}
      {test.isSuccess && tested && <Notice tone="success">{unconfirmed(tested) ? tx('Onay isteği adrese gönderilmek üzere kuyruğa alındı; sonucu Gönderim geçmişi sekmesinde görün.') : tx('Test bildirimi kuyruğa alındı; sonucu Gönderim geçmişi sekmesinde görün.')}</Notice>}
      <DataTable rows={table.items} columns={columns} keyExtractor={channel => channel.id} caption={tx('Kanallar')}
        sort={{ key: table.sort.key, direction: table.sort.dir, first: table.first, onChange: (key, dir) => table.setSort(key as 'name' | 'status' | 'lastDelivery', dir) }}
        toolbar={{ extra: addButton, search: { value: table.search, onChange: table.setSearch, label: tx('Kanal ara'), placeholder: tx('Kanal veya hedef') }, facets: [{ key: 'enabled', label: tx('Durum'), value: enabledFilter, options: [{ value: '', label: tx('Tümü') }, { value: 'enabled', label: tx('Etkin') }, { value: 'disabled', label: tx('Devre dışı') }], onChange: value => { setEnabledFilter(value); table.setPage(1) } }], onClear: () => { table.setSearch(''); setEnabledFilter('') } }}
        filtering={table.filtering || enabledFilter !== ''}
        onClearFilters={table.filtering || enabledFilter !== '' ? () => { table.setSearch(''); setEnabledFilter('') } : undefined}
        pagination={{ page: table.page, pageSize: table.pageSize, totalCount: table.total, onPageChange: table.setPage, pageSizeOptions: table.pageSizes, onPageSizeChange: table.setPageSize }}
        rowActionsLabel={channel => channel.name}
        rowActions={channel => <>
          <DropdownMenuItem onClick={() => setTarget({ channel, dialog: 'edit' })}>{tx('Düzenle')}</DropdownMenuItem>
          <DropdownMenuItem disabled={test.isPending} onClick={() => test.mutate(channel.id)}>{unconfirmed(channel) ? tx('Onay isteğini yeniden gönder') : tx('Test gönder')}</DropdownMenuItem>
          <DropdownMenuItem disabled={toggle.isPending} onClick={() => toggle.mutate({ id: channel.id, enabled: !channel.enabled })}>{channel.enabled ? tx('Devre dışı bırak') : tx('Etkinleştir')}</DropdownMenuItem>
          {usesSecret(channel) && channel.hasSecret && <DropdownMenuItem onClick={() => setTarget({ channel, dialog: 'clearSecret' })}>{tx('Secret temizle')}</DropdownMenuItem>}
          <DropdownMenuItem variant="destructive" onClick={() => setTarget({ channel, dialog: 'delete' })}>{tx('Sil')}</DropdownMenuItem>
        </>}
        details={channel => [
          { label: tx('Kanal kimliği'), value: channel.id },
          { label: tx('Oluşturma'), value: formatDateTime(channel.createdAt) },
          { label: tx('Son güncelleme'), value: formatDateTime(channel.updatedAt) },
          ...(channel.lastDelivery?.errorCode ? [{ label: tx('Hata kodu'), value: channel.lastDelivery.errorCode }] : []),
          ...(channel.secretUpdatedAt ? [{ label: tx('Gizli anahtar güncelleme zamanı'), value: formatDateTime(channel.secretUpdatedAt) }] : []),
          ...(channel.kind === 'webhook' ? [{ label: tx('Kimlik doğrulama'), value: authenticationLabels[channel.authentication]! }] : []),
          ...(usesSecret(channel) ? [{ label: tx('Gizli anahtar'), value: channel.hasSecret ? tx('Secret kayıtlı') : tx('Secret ayarlanmadı') }] : []),
        ]}
        isPending={channels.isPending} error={channels.error} onRetry={() => void channels.refetch()}
        emptyMessage={tx('Henüz bildirim kanalı yok.')} />
    </div>
    {adding && <AddChannelDialog onClose={() => setAdding(false)} />}
    {target && <ChannelDialogs channel={target.channel} dialog={target.dialog} onClose={() => setTarget(null)} />}
  </Section>
}
