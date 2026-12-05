import { tx, useLanguage } from '@/lib/i18n'
import { useState } from 'react'
import { MoreHorizontal } from 'lucide-react'
import { Button } from '@/components/ui/button'
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuTrigger } from '@/components/ui/dropdown-menu'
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
import { TechnicalDetails } from '@/components/ui/technical-details'
import { actionName } from '@/lib/accessible-name'

type Dialog = 'edit' | 'clearSecret' | 'delete'

const usesSecret = (channel: NotificationChannel) => channel.kind === 'webhook' && channel.authentication !== 'none'
const unconfirmed = (channel: NotificationChannel) => channel.kind === 'email' && channel.recipientVerified === false

function ChannelDialogs({ channel, dialog, onClose }: { channel: NotificationChannel; dialog: Dialog; onClose: () => void }) {
  useLanguage()
  const clearSecret = useClearChannelSecret()
  const remove = useDeleteChannel()
  return <>
    {dialog === 'edit' && <EditChannelDialog channel={channel} onClose={onClose} />}
    <ConfirmDialog open={dialog === 'clearSecret'} onClose={onClose} title={tx("“{0}” secret’ı temizlensin mi?", { "0": channel.name })} confirmLabel={tx("Secret’ı temizle")}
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
  const addButton = large ? <Button onClick={() => setAdding(true)}>{tx("Kanal ekle")}</Button> : undefined

  const columns: Column<NotificationChannel>[] = [
    {
      key: 'name', header: tx('Kanal'), card: 'title', wrap: true,
      render: channel => <><span className="block font-medium">{channel.name}</span><span className="block break-all text-sm text-muted-foreground">{kindLabels[channel.kind]} · {channel.targetDisplay}</span></>,
    },
    {
      key: 'status', header: tx('Durum'), card: 'status',
      render: channel => <span className="flex flex-wrap gap-1">
        <StatusBadge status={channel.enabled ? 'Active' : 'Disabled'} />
        {channel.kind === 'email' && <StatusBadge variant={channel.recipientVerified ? 'success' : 'warning'}>{channel.recipientVerified ? tx('Adres onaylandı') : tx('Adres onayı bekleniyor')}</StatusBadge>}
      </span>,
    },
    {
      key: 'lastDelivery', header: tx('Son gönderim'),
      render: channel => channel.lastDelivery
        ? <span className="flex flex-wrap items-center gap-2"><StatusBadge domain="delivery" status={channel.lastDelivery.status} /><time dateTime={channel.lastDelivery.at} title={formatDateTime(channel.lastDelivery.at)}>{formatRelativeTime(channel.lastDelivery.at)}</time></span>
        : tx('Henüz gönderim yok'),
    },
    {
      key: 'details', header: tx('Ayrıntılar'), card: 'hidden', wrap: true,
      render: channel => <TechnicalDetails items={[
        { label: tx('Kanal kimliği'), value: channel.id },
        { label: tx('Oluşturma'), value: formatDateTime(channel.createdAt) },
        { label: tx('Son güncelleme'), value: formatDateTime(channel.updatedAt) },
        ...(channel.lastDelivery?.errorCode ? [{ label: tx('Hata kodu'), value: channel.lastDelivery.errorCode }] : []),
        ...(channel.secretUpdatedAt ? [{ label: tx('Gizli anahtar güncelleme zamanı'), value: formatDateTime(channel.secretUpdatedAt) }] : []),
        ...(channel.kind === 'webhook' ? [{ label: tx('Kimlik doğrulama'), value: authenticationLabels[channel.authentication] }] : []),
        ...(usesSecret(channel) ? [{ label: tx('Gizli anahtar'), value: channel.hasSecret ? tx('Secret kayıtlı') : tx('Secret ayarlanmadı') }] : []),
      ]} />,
    },
    ...(large ? [{
      key: 'actions', header: tx('İşlemler'), card: 'actions' as const,
      render: (channel: NotificationChannel) => <DropdownMenu>
        <DropdownMenuTrigger render={<Button size="icon" variant="ghost" aria-label={actionName(tx('İşlemler'), channel.name)} />}>
          <MoreHorizontal aria-hidden="true" className="size-4" />
        </DropdownMenuTrigger>
        <DropdownMenuContent>
          <DropdownMenuItem onClick={() => setTarget({ channel, dialog: 'edit' })}>{tx('Düzenle')}</DropdownMenuItem>
          <DropdownMenuItem disabled={test.isPending} onClick={() => test.mutate(channel.id)}>{unconfirmed(channel) ? tx('Onay isteğini yeniden gönder') : tx('Test gönder')}</DropdownMenuItem>
          <DropdownMenuItem disabled={toggle.isPending} onClick={() => toggle.mutate({ id: channel.id, enabled: !channel.enabled })}>{channel.enabled ? tx('Devre dışı bırak') : tx('Etkinleştir')}</DropdownMenuItem>
          {usesSecret(channel) && channel.hasSecret && <DropdownMenuItem onClick={() => setTarget({ channel, dialog: 'clearSecret' })}>{tx('Secret temizle')}</DropdownMenuItem>}
          <DropdownMenuItem variant="destructive" onClick={() => setTarget({ channel, dialog: 'delete' })}>{tx('Sil')}</DropdownMenuItem>
        </DropdownMenuContent>
      </DropdownMenu>,
    }] : []),
  ]

  return <Section title={tx("Kanallar")} description={tx("Bildirimlerin gönderileceği adresler. Hedefler güvenlik için yalnızca kısaltılmış biçimde gösterilir.")} actions={items.length ? addButton : undefined}>
    <div className="space-y-4">
      {toggle.error && <ErrorNotice error={toggle.error} />}
      {test.error && <ErrorNotice error={test.error} />}
      {test.isSuccess && tested && <Notice tone="success">{unconfirmed(tested) ? tx('Onay isteği adrese gönderilmek üzere kuyruğa alındı; sonucu Gönderim geçmişi sekmesinde görün.') : tx('Test bildirimi kuyruğa alındı; sonucu Gönderim geçmişi sekmesinde görün.')}</Notice>}
      <DataTable rows={items} columns={columns} keyExtractor={channel => channel.id} caption={tx('Kanallar')}
        isPending={channels.isPending} error={channels.error} onRetry={() => void channels.refetch()}
        emptyMessage={tx('Henüz bildirim kanalı yok.')} emptyAction={addButton} />
    </div>
    {adding && <AddChannelDialog onClose={() => setAdding(false)} />}
    {target && <ChannelDialogs channel={target.channel} dialog={target.dialog} onClose={() => setTarget(null)} />}
  </Section>
}
