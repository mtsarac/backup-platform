import { useEffect, useState, type FormEvent } from 'react'
import { Link } from 'react-router-dom'
import { useMutation, useQueryClient } from '@tanstack/react-query'
import type { Column } from '@/components/data/data-list'
import { DataTable } from '@/components/data/data-table'
import { Button } from '@/components/ui/button'
import { DropdownMenuItem } from '@/components/ui/dropdown-menu'
import { Field } from '@/components/ui/field'
import { linkClass } from '@/components/ui/form-styles'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { Section } from '@/components/ui/section'
import { TextInput } from '@/components/ui/text-input'
import { focusOnMount } from '@/lib/focus-on-mount'
import { apiRequest } from '@/lib/api/client'
import { failureMessage } from '@/lib/api/failure-messages'
import { formatDateTime } from '@/lib/format'
import { tx, useLanguage } from '@/lib/i18n'
import { eventTypeLabels, kindLabels } from '@/features/notifications/labels'
import { sortProps, useListState } from '@/features/lists/use-list-state'
import { toServerQuery } from '@/features/lists/server-list-query'
import { failedDeliveryKeys, retentionKey, useFailedDeliveries } from './hooks'
import type { FailedDelivery, NotificationHistoryRetention as Retention } from './types'

const listConfig = {
  search: true,
  filters: { channelKind: ['email', 'webhook', 'sms'], status: ['failed', 'suppressed', 'all'] },
  sort: { first: { createdAt: 'desc', kind: 'asc', eventType: 'asc', channel: 'asc', attempts: 'desc' }, default: { key: 'createdAt', dir: 'desc' } },
} as const
const eventText = (item: FailedDelivery) => [item.subjectName, eventTypeLabels[item.eventType] ?? item.eventType].filter(Boolean).join(' · ')
const channelText = (item: FailedDelivery) => `${item.channelName} · ${item.targetDisplay}`
const suppressed = (item: FailedDelivery) => item.errorCode === 'hourly_cap' || item.errorCode === 'burst_limited'

function deliveryTarget(item: FailedDelivery): { href: string; label: string } {
  const tenant = encodeURIComponent(item.tenantId)
  if (item.channelKind === 'webhook' || item.eventType === 'test') return { href: '/platform/notification-transports', label: tx('Bildirim ayarlarına git') }
  if (item.eventType === 'demo_request_created') return { href: '/platform/demo-requests', label: tx('Demo taleplerine git') }
  if (item.eventType === 'failed_run_digest') return { href: '/platform/audit', label: tx('Denetim kaydına git') }
  if (item.eventType === 'agent_offline' || item.eventType === 'silent_agents') return { href: `/platform/agents?tenantId=${tenant}`, label: tx('Bilgisayarlara git') }
  if (item.eventType.startsWith('backup_') || item.eventType.startsWith('replica_')) return { href: `/platform/tenants/${tenant}`, label: tx('Çalışma alanına git') }
  return { href: `/platform/tenants/${tenant}`, label: tx('Çalışma alanına git') }
}

export function NotificationAdministration() {
  useLanguage()
  const state = useListState(listConfig)
  const client = useQueryClient()
  const failed = useFailedDeliveries({ ...toServerQuery(state), channelKind: state.filters.channelKind || undefined, status: state.filters.status || undefined })
  const retry = useMutation({ mutationFn: (id: string) => apiRequest<void>(`platform/notifications/deliveries/${encodeURIComponent(id)}/retry`, { method: 'POST' }), onSuccess: () => client.invalidateQueries({ queryKey: failedDeliveryKeys.all }) })

  const columns: Column<FailedDelivery>[] = [
    { key: 'eventType', card: 'title', header: tx('Olay'), sortable: true, width: 'w-[32%]', render: item => {
      const target = deliveryTarget(item)
      return <div className="min-w-0 space-y-0.5"><span className="font-medium">{eventText(item)}</span><Link className={`block text-xs ${linkClass}`} to={target.href}>{target.label}</Link></div>
    } },
    { key: 'channel', header: tx('Kanal'), sortable: true, width: 'w-[20%]', render: channelText },
    { key: 'tenant', header: tx('Çalışma alanı'), hiddenByDefault: true, render: item => item.tenantId },
    { key: 'createdAt', header: tx('Zaman'), sortable: true, width: 'w-[14%]', render: item => formatDateTime(item.createdAt) },
    { key: 'attempts', header: tx('Deneme'), sortable: true, hiddenByDefault: true, numeric: true, render: item => item.attempts },
    { key: 'errorCode', header: tx('Durum'), width: 'w-[18%]', render: item => failureMessage(item.errorCode) },
  ]
  const details = (item: FailedDelivery) => [{ label: tx('Olay'), value: eventText(item) }, { label: tx('Kanal'), value: channelText(item) }, ...(item.errorCode ? [{ label: tx('Hata kodu'), value: item.errorCode }] : [])]
  const toolbar = {
    search: { value: state.search, onChange: state.setSearch, label: tx('Gönderim ara'), placeholder: tx('Kanal, hedef veya olay') },
    facets: [
      { key: 'channelKind', label: tx('Kanal'), value: state.filters.channelKind, options: [{ value: '', label: tx('Tümü') }, ...Object.entries(kindLabels).map(([value, label]) => ({ value, label }))], onChange: (value: string) => state.setFilter('channelKind', value) },
      { key: 'status', label: tx('Durum'), value: state.filters.status, options: [{ value: '', label: tx('Başarısız') }, { value: 'suppressed', label: tx('Sınır aşıldı') }, { value: 'all', label: tx('Tümü') }], onChange: (value: string) => state.setFilter('status', value) },
    ],
    active: state.filtering,
    onClear: state.clear,
  }
  return <Section card flush title={tx('Başarısız bildirim gönderimleri')}>
          {retry.error && <ErrorNotice error={retry.error} />}
          <DataTable caption={tx('Başarısız bildirim gönderimleri')} rows={failed.data?.items ?? []} columns={columns} keyExtractor={item => item.id} sort={sortProps(state)} details={details}
            toolbar={failed.data && (failed.data.items.length > 0 || state.filtering) ? toolbar : undefined}
            isPending={failed.isPending} error={failed.error} onRetry={() => void failed.refetch()}
            emptyMessage={state.filtering ? tx('Aramayla eşleşen kayıt yok.') : tx('Başarısız bildirim gönderimi yok.')}
            onClearFilters={state.filtering ? state.clear : undefined}
            rowActions={item => suppressed(item) ? null : <DropdownMenuItem onClick={() => retry.mutate(item.id)}>{tx('Gönderimi yeniden dene')}</DropdownMenuItem>}
            rowActionsLabel={item => item.subjectName ?? item.eventType}
            pagination={failed.data ? { page: state.page, pageSize: state.pageSize, totalCount: failed.data.totalCount, onPageChange: state.setPage, pageSizeOptions: state.pageSizes, onPageSizeChange: state.setPageSize, disabled: failed.isFetching, label: tx('Başarısız gönderim sayfaları') } : undefined} />
  </Section>
}

export function RetentionForm({ days: saved, onCancel, onDirtyChange }: { days: number; onCancel: () => void; onDirtyChange: (dirty: boolean) => void }) {
  useLanguage()
  const client = useQueryClient()
  const [value, setDays] = useState(String(saved))
  const save = useMutation({ mutationFn: (retentionDays: number) => apiRequest<Retention>('platform/notifications/history-retention', { method: 'PUT', json: { retentionDays } }), onSuccess: (data) => { client.setQueryData(retentionKey, data); setDays(String(data.retentionDays)) } })
  const daysNumber = Number(value)
  const valid = /^\d+$/.test(value) && Number.isSafeInteger(daysNumber) && daysNumber >= 1 && daysNumber <= 36500
  const dirty = value !== String(saved)
  useEffect(() => onDirtyChange(dirty), [dirty, onDirtyChange])
  function submit(event: FormEvent) { event.preventDefault(); if (valid) save.mutate(daysNumber) }
  return <Section card headingRef={focusOnMount} title={tx('Bildirim geçmişi saklama süresi')} description={tx('Bildirim geçmişi bu süreden sonra silinir; denetim geçmişi etkilenmez.')}>
    <form onSubmit={submit} noValidate className="space-y-3">
      <Field label={tx('Saklama süresi (gün)')} hint={tx('1 ile 36500 arasında bir tam sayı girin.')} required>
        {(control) => <TextInput {...control} type="number" min={1} max={36500} step={1} required value={value} onChange={(event) => setDays(event.target.value)} />}
      </Field>
      {save.error && <ErrorNotice error={save.error} />}
      {save.isSuccess && <Notice tone="success">{tx('Saklama süresi kaydedildi.')}</Notice>}
      <div className="flex gap-2">
        <Button type="submit" disabled={!valid || save.isPending}>{save.isPending ? tx('Kaydediliyor…') : tx('Saklama süresini kaydet')}</Button>
        <Button type="button" variant="outline" disabled={save.isPending} onClick={onCancel}>{tx('Vazgeç')}</Button>
      </div>
    </form>
  </Section>
}
