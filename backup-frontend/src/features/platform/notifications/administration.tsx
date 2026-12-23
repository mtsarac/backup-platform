import { useEffect, useState, type FormEvent } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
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
import { formatDateTime } from '@/lib/format'
import { tx, useLanguage } from '@/lib/i18n'
import { eventTypeLabels } from '@/features/notifications/labels'
import { toServerQuery } from '@/features/lists/server-list-query'
import { sortProps, useListState } from '@/features/lists/use-list-state'
import { failedDeliveryKeys, useFailedDeliveries } from './hooks'
import type { FailedDelivery, NotificationHistoryRetention as Retention } from './types'

const retentionKey = ['platform', 'notification-history-retention'] as const

const listConfig = {
  search: true,
  sort: { first: { createdAt: 'desc', kind: 'asc', eventType: 'asc', channel: 'asc', attempts: 'desc' }, default: { key: 'createdAt', dir: 'desc' } },
  pageSize: 20,
} as const
export function NotificationAdministration() {
  useLanguage()
  const state = useListState(listConfig)
  const client = useQueryClient()
  const failed = useFailedDeliveries(toServerQuery(state))
  const retry = useMutation({ mutationFn: (id: string) => apiRequest<void>(`platform/notifications/deliveries/${encodeURIComponent(id)}/retry`, { method: 'POST' }), onSuccess: () => client.invalidateQueries({ queryKey: failedDeliveryKeys.all }) })

  const columns: Column<FailedDelivery>[] = [
    { key: 'eventType', card: 'title', header: tx('Olay'), sortable: true, render: item => <span className="font-medium">{eventTypeLabels[item.eventType as keyof typeof eventTypeLabels] ?? item.eventType} · {item.subjectName}</span> },
    { key: 'channel', header: tx('Kanal'), sortable: true, render: item => `${item.channelName} · ${item.targetDisplay}` },
    { key: 'tenant', header: tx('Çalışma alanı'), render: item => item.tenantId },
    { key: 'createdAt', header: tx('Zaman'), sortable: true, render: item => formatDateTime(item.createdAt) },
    { key: 'attempts', header: tx('Deneme'), sortable: true, numeric: true, render: item => item.attempts },
    { key: 'errorCode', header: tx('Hata kodu'), render: item => item.errorCode ?? '-' },
  ]
  const toolbar = {
    search: { value: state.search, onChange: state.setSearch, label: tx('Gönderim ara'), placeholder: tx('Kanal, hedef veya olay') },
    onClear: state.filtering ? state.clear : undefined,
  }
  return <Section card flush title={tx('Başarısız bildirim gönderimleri')}>
          {retry.error && <ErrorNotice error={retry.error} />}
          <DataTable caption={tx('Başarısız bildirim gönderimleri')} rows={failed.data?.items ?? []} columns={columns} keyExtractor={item => item.id} sort={sortProps(state)}
            toolbar={failed.data && (failed.data.items.length > 0 || state.filtering) ? toolbar : undefined}
            isPending={failed.isPending} error={failed.error} onRetry={() => void failed.refetch()}
            emptyMessage={state.filtering ? tx('Aramayla eşleşen kayıt yok.') : tx('Başarısız bildirim gönderimi yok.')}
            onClearFilters={state.filtering ? state.clear : undefined}
            rowActions={item => <DropdownMenuItem onClick={() => retry.mutate(item.id)}>{tx('Gönderimi yeniden dene')}</DropdownMenuItem>}
            rowActionsLabel={item => item.subjectName ?? item.eventType}
            pagination={failed.data ? { page: state.page, pageSize: state.pageSize, totalCount: failed.data.totalCount, onPageChange: state.setPage, pageSizeOptions: state.pageSizes, onPageSizeChange: state.setPageSize, disabled: failed.isFetching, label: tx('Başarısız gönderim sayfaları') } : undefined} />
  </Section>
}

export function useNotificationHistoryRetention() {
  return useQuery({ queryKey: retentionKey, queryFn: ({ signal }) => apiRequest<Retention>('platform/notifications/history-retention', { signal }) })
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
  return <Section card headingRef={focusOnMount} title={tx('Bildirim geçmişi saklama süresi')} description={tx('Bildirim geçmişi bu süreden sonra silinir; denetim geçmişi etkilenmez.')} headerClassName="flex-nowrap" actions={<span className="flex items-center gap-2 whitespace-nowrap">
    <Button type="button" variant="outline" disabled={save.isPending} onClick={onCancel}>{tx('Vazgeç')}</Button>
    <Button type="submit" form="notification-retention-form" disabled={!valid || save.isPending}>{save.isPending ? tx('Kaydediliyor…') : tx('Saklama süresini kaydet')}</Button>
  </span>}>
    <form id="notification-retention-form" onSubmit={submit} noValidate className="space-y-3">
      <Field label={tx('Saklama süresi (gün)')} hint={tx('1 ile 36500 arasında bir tam sayı girin.')} required>
        {(control) => <TextInput {...control} type="number" min={1} max={36500} step={1} required value={value} onChange={(event) => setDays(event.target.value)} />}
      </Field>
      {save.error && <ErrorNotice error={save.error} />}
      {save.isSuccess && <Notice tone="success">{tx('Saklama süresi kaydedildi.')}</Notice>}
    </form>
  </Section>
}
