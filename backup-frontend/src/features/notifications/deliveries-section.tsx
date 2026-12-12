import { tx, useLanguage } from '@/lib/i18n'
import type { Column } from '@/components/data/data-list'
import { DataTable } from '@/components/data/data-table'
import { Button } from '@/components/ui/button'
import { Field } from '@/components/ui/field'
import { Section } from '@/components/ui/section'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { StatusBadge } from '@/components/ui/status-badge'
import { DetailList } from './detail-list'
import { ListToolbar } from '@/features/lists/list-toolbar'
import { toServerQuery } from '@/features/lists/server-list-query'
import { sortProps, useListState } from '@/features/lists/use-list-state'
import { useNotificationDeliveries } from './hooks'
import { eventTypeLabels, kindLabels, phaseLabels, severityLabels } from './labels'
import { channelKinds, deliveryStatuses, eventTypes, visibleChannelKinds, visibleEventTypes } from './types'
import type { NotificationDelivery } from './types'
import { formatDateTime, formatRelativeTime } from '@/lib/format'
import { statusLabel } from '@/lib/status'

const listConfig = {
  search: true,
  filters: { status: deliveryStatuses, kind: channelKinds, eventType: [...eventTypes, 'test'] },
  sort: { first: { createdAt: 'desc', status: 'asc', kind: 'asc', eventType: 'asc', channel: 'asc', attempts: 'desc' }, default: { key: 'createdAt', dir: 'desc' } },
  pageKey: 'deliveries-page',
  paramPrefix: 'deliveries-',
} as const

type FilterName = 'status' | 'kind' | 'eventType'

export function DeliveriesSection() {
  useLanguage()
  const state = useListState(listConfig)
  const deliveries = useNotificationDeliveries(toServerQuery(state))
  const data = deliveries.data
  const columns: Column<NotificationDelivery>[] = [
    {
      key: 'createdAt', header: tx('Zaman'), sortable: true,
      render: delivery => <time dateTime={delivery.createdAt} title={formatDateTime(delivery.createdAt)}>{formatRelativeTime(delivery.createdAt)}</time>,
    },
    {
      key: 'eventType', header: tx('Olay türü'), sortable: true, card: 'title', wrap: true,
      render: delivery => tx('{0} · {1}', { '0': eventTypeLabels[delivery.eventType] ?? delivery.eventType, '1': delivery.subjectName }),
    },
    {
      key: 'channel', header: tx('Kanal'), sortable: true, wrap: true,
      render: delivery => <><span className="block">{delivery.channelName}</span><span className="block break-all text-sm text-muted-foreground">{kindLabels[delivery.channelKind]} · {delivery.targetDisplay}</span></>,
    },
    { key: 'status', header: tx('Durum'), sortable: true, card: 'status', render: delivery => <StatusBadge domain="delivery" status={delivery.status} /> },
    { key: 'attempts', header: tx('Deneme'), sortable: true, render: delivery => delivery.attempts },
    { key: 'errorCode', header: tx('Hata kodu'), wrap: true, render: delivery => delivery.errorCode ?? '-' },
    {
      key: 'details', header: tx('Ayrıntılar'), card: 'hidden', wrap: true,
      render: delivery => <DetailList items={[
        { label: tx('Gönderim kimliği'), value: delivery.id },
        { label: tx('Olay kimliği'), value: delivery.eventId },
        { label: tx('Olay türü'), value: delivery.eventType },
        { label: tx('Aşama'), value: phaseLabels[delivery.phase] ?? delivery.phase },
        { label: tx('Önem düzeyi'), value: severityLabels[delivery.severity] ?? delivery.severity },
        ...(delivery.nextAttemptAt ? [{ label: tx('Sonraki deneme'), value: formatDateTime(delivery.nextAttemptAt) }] : []),
        ...(delivery.sentAt ? [{ label: tx('Gönderilme zamanı'), value: formatDateTime(delivery.sentAt) }] : []),
      ]} />,
    },
  ]
  const all = tx('Tümü')
  const filters: { name: FilterName; label: string; names: Record<string, string> }[] = [
    { name: 'status', label: tx('Durum'), names: { '': all, ...Object.fromEntries(deliveryStatuses.map(item => [item, statusLabel('delivery', item)])) } },
    { name: 'kind', label: tx('Kanal türü'), names: { '': all, ...Object.fromEntries(visibleChannelKinds().map(item => [item, kindLabels[item]])) } },
    { name: 'eventType', label: tx('Olay türü'), names: { '': all, ...Object.fromEntries([...visibleEventTypes(), 'test' as const].map(item => [item, eventTypeLabels[item]])) } },
  ]

  return <Section title={tx("Gönderim geçmişi")} description={tx("En yeni bildirim gönderimleri; silinen kanalların kayıtları korunur.")}>
    <div className="space-y-4">
      <ListToolbar state={state} label={tx("Gönderim filtreleri")} search={{ label: tx("Gönderim ara"), placeholder: tx("Kanal, hedef veya olay") }} total={data?.totalCount}>
        {filters.map(({ name, label, names }) => <Field key={name} label={label}>{control =>
          <Select value={state.filters[name]} onValueChange={value => state.setFilter(name, value ?? '')}>
            <SelectTrigger {...control}><SelectValue>{(value: string) => names[value]}</SelectValue></SelectTrigger>
            <SelectContent>{Object.entries(names).map(([value, text]) => <SelectItem key={value} value={value}>{text}</SelectItem>)}</SelectContent>
          </Select>}
        </Field>)}
      </ListToolbar>
      <DataTable
        rows={data?.items ?? []}
        columns={columns}
        keyExtractor={delivery => delivery.id}
        caption={tx('Gönderim geçmişi')}
        sort={sortProps(state)}
        isPending={deliveries.isPending}
        error={deliveries.error}
        onRetry={() => void deliveries.refetch()}
        emptyMessage={state.filtering ? tx("Aramayla eşleşen kayıt yok.") : tx("Gönderim kaydı bulunamadı.")}
        emptyAction={state.filtering ? undefined : <Button disabled={deliveries.isFetching} onClick={() => void deliveries.refetch()}>{tx('Yenile')}</Button>}
        onClearFilters={state.filtering ? state.clear : undefined}
        pagination={data && data.totalCount > 0 ? { page: state.page, pageSize: state.pageSize, totalCount: data.totalCount, onPageChange: state.setPage } : undefined}
      />
    </div>
  </Section>
}
