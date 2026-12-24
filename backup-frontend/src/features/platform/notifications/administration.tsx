import { useEffect, useState, type FormEvent } from 'react'
import { Link } from 'react-router-dom'
import { useMutation, useQueryClient } from '@tanstack/react-query'
import type { Column } from '@/components/data/data-list'
import { DataTable } from '@/components/data/data-table'
import { Button } from '@/components/ui/button'
import { DropdownMenuItem } from '@/components/ui/dropdown-menu'
import { Field } from '@/components/ui/field'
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
  sort: { first: { createdAt: 'desc', eventType: 'asc' }, default: { key: 'createdAt', dir: 'desc' } },
} as const
const eventText = (item: FailedDelivery) => [item.subjectName, eventTypeLabels[item.eventType] ?? item.eventType].filter(Boolean).join(' · ')
const channelText = (item: FailedDelivery) => `${kindLabels[item.channelKind] ?? item.channelName} · ${item.targetDisplay}`
const storedChannelText = (item: FailedDelivery) => `${item.channelName} · ${item.targetDisplay}`
const suppressed = (item: FailedDelivery) => item.errorCode === 'hourly_cap' || item.errorCode === 'burst_limited'
const emptyTenantId = '00000000-0000-0000-0000-000000000000'
const hasTenant = (item: FailedDelivery) => Boolean(item.tenantId) && item.tenantId !== emptyTenantId

function deliveryTarget(item: FailedDelivery): { href: string; label: string } | null {
  const tenant = encodeURIComponent(item.tenantId)
  if (item.eventType === 'storage_area_capacity') return { href: '/platform/storage/areas', label: tx('Depolama alanlarına git') }
  if (item.eventType === 'certificate_expiry') return { href: '/platform?tab=certificates', label: tx('Sertifikalara git') }
  if (item.eventType === 'demo_request_created') return { href: '/platform/demo-requests', label: tx('Demo taleplerine git') }
  if (item.channelKind === 'webhook' || item.eventType === 'test') return { href: '/platform/notification-transports', label: tx('Bildirim ayarlarına git') }
  if (item.eventType === 'agent_offline' || item.eventType === 'silent_agents') return { href: hasTenant(item) ? `/platform/agents?tenantId=${tenant}` : '/platform/agents', label: tx('Bilgisayarlara git') }
  return hasTenant(item) ? { href: `/platform/tenants/${tenant}`, label: tx('Çalışma alanına git') } : null
}

export function NotificationAdministration() {
  useLanguage()
  const state = useListState(listConfig)
  const client = useQueryClient()
  const failed = useFailedDeliveries({ ...toServerQuery(state), channelKind: state.filters.channelKind || undefined, status: state.filters.status || undefined })
  const retry = useMutation({ mutationFn: (id: string) => apiRequest<void>(`platform/notifications/deliveries/${encodeURIComponent(id)}/retry`, { method: 'POST' }), onSuccess: () => client.invalidateQueries({ queryKey: failedDeliveryKeys.all }) })

  const columns: Column<FailedDelivery>[] = [
    { key: 'eventType', card: 'title', header: tx('Olay'), sortable: true, wrap: true, render: item => <div className="min-w-0 space-y-0.5"><span className="font-medium break-words">{eventText(item)}</span><span className="block text-xs text-muted-foreground break-words">{channelText(item)}</span></div> },
    { key: 'reason', header: tx('Neden'), wrap: true, render: item => failureMessage(item.errorCode) },
    { key: 'createdAt', header: tx('Zaman'), sortable: true, wrap: true, render: item => formatDateTime(item.createdAt) },
  ]
  const details = (item: FailedDelivery) => {
    const target = deliveryTarget(item)
    return [
      { label: tx('Olay'), value: eventText(item) },
      { label: tx('Kanal'), value: storedChannelText(item) },
      { label: tx('Neden'), value: failureMessage(item.errorCode) },
      ...(item.errorCode ? [{ label: tx('Hata kodu'), value: item.errorCode }] : []),
      { label: tx('Çalışma alanı'), value: item.tenantId },
      { label: tx('Deneme'), value: String(item.attempts) },
      { label: tx('Sonraki deneme'), value: item.nextAttemptAt ? formatDateTime(item.nextAttemptAt) : tx('Yok') },
      ...(target ? [{ label: tx('Bağlantı'), value: target.href }] : []),
    ]
  }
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
            rowActions={item => {
              const target = deliveryTarget(item)
              return <>
                {target && <DropdownMenuItem render={<Link to={target.href}>{target.label}</Link>} />}
                {!suppressed(item) && <DropdownMenuItem onClick={() => retry.mutate(item.id)}>{tx('Gönderimi yeniden dene')}</DropdownMenuItem>}
              </>
            }}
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
