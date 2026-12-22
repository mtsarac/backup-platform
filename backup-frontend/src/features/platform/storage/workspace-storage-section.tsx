import { tx, useLanguage } from '@/lib/i18n'
import { useEffect, useState } from 'react'
import { useQueryClient } from '@tanstack/react-query'
import { HardDrive } from 'lucide-react'
import { Button } from '@/components/ui/button'
import { CheckField } from '@/components/ui/check-field'
import { Dialog, DialogBody, DialogFooter, DialogHeader, DialogPopup } from '@/components/ui/dialog-parts'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { StatusBadge } from '@/components/ui/status-badge'
import { Field } from '@/components/ui/field'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { TechnicalDetails } from '@/components/ui/technical-details'
import { QueryState } from '@/components/data/query-state'
import { platformOnlyMessage, failureMessage } from '@/lib/api/failure-messages'
import { formatBytes } from '@/lib/format'
import { platformKeys } from '@/features/platform/hooks'
import { statusLabel } from '@/lib/status'
import type { StorageArea } from './api'
import { useRequestWorkspaceMove, useRetryMoveCleanup, useWorkspaceMove, useWorkspaceStorage } from './hooks'

function canAccept(area: StorageArea) {
  return area.enabled && area.capacity.available && area.capacity.allocatableBytes > 0
}

function areaReason(area: StorageArea) {
  if (!area.enabled) return tx('Devre dışı')
  if (!area.capacity.available) return tx('Kullanılamıyor')
  if (area.capacity.allocatableBytes <= 0) return tx('Yeterli boş alan yok')
  return undefined
}

function MoveProgress({ moveId, onClose }: { moveId: string; onClose: () => void }) {
  useLanguage()
  const client = useQueryClient()
  const move = useWorkspaceMove(moveId)
  const retry = useRetryMoveCleanup(moveId)
  const record = move.data
  const completed = record?.state === 'completed'

  useEffect(() => {
    if (completed) void client.invalidateQueries({ queryKey: platformKeys.storage })
  }, [completed, client])

  return <>
    <DialogHeader title={tx('Depolama taşıması')} description={tx('Bu pencereyi kapatabilirsiniz; taşıma arka planda sürer.')} />
    <DialogBody>
      {move.isPending && <p className="text-sm text-muted-foreground">{tx('Taşıma kaydı yükleniyor…')}</p>}
      {move.error && <ErrorNotice error={move.error} />}
      {record && <div className="space-y-3" aria-live="polite">
        <StatusBadge domain="storageMove" status={record.state} />
        <dl className="grid gap-2 text-sm sm:grid-cols-2">
          <div><dt className="text-muted-foreground">{tx('Kopyalanan')}</dt><dd className="tabular-nums text-foreground">{formatBytes(record.copiedBytes)} / {formatBytes(record.totalBytes)}</dd></div>
          <div><dt className="text-muted-foreground">{tx('Doğrulanan')}</dt><dd className="tabular-nums text-foreground">{formatBytes(record.verifiedBytes)} / {formatBytes(record.totalBytes)}</dd></div>
          <div><dt className="text-muted-foreground">{tx('Ayrılan alan')}</dt><dd className="tabular-nums text-foreground">{formatBytes(record.reservedBytes)}</dd></div>
          <div><dt className="text-muted-foreground">{tx('Temizlik durumu')}</dt><dd className="text-foreground">{statusLabel('storageMoveCleanup', record.cleanupState)}</dd></div>
        </dl>
        {record.lastError && record.cleanupState !== 'failed' && <Notice tone="warning">{failureMessage(record.lastError)}</Notice>}
        {record.cleanupState === 'failed' && <ErrorNotice what={tx('Kaynak klasör temizlenemedi.')}
          dataImpact={tx('Taşınan çalışma alanı yeni alanda çalışıyor; eski kaynak klasör kaldı. Temizlik tamamlanana kadar yeni bir taşıma başlatılamaz.')}
          control={<Button variant="outline" disabled={retry.isPending} onClick={() => retry.mutate()}>{retry.isPending ? tx('İşleniyor…') : tx('Temizliği yeniden dene')}</Button>} />}
        {retry.error && <ErrorNotice error={retry.error} />}
        {completed && <Notice tone="success">{tx('Taşıma tamamlandı; çalışma alanı yeni depolama alanına bağlandı.')}</Notice>}
        {record.state === 'failed' && <ErrorNotice what={tx('Taşıma tamamlanamadı; çalışma alanı özgün depolama alanında kaldı.')} />}
      </div>}
    </DialogBody>
    <DialogFooter>
      <Button variant="outline" onClick={onClose}>{tx('Kapat')}</Button>
    </DialogFooter>
  </>
}

function MoveForm({ workspaceId, workspaceName, sourceArea, areas, onStarted }: {
  workspaceId: string; workspaceName: string; sourceArea: StorageArea; areas: StorageArea[]; onStarted: (moveId: string) => void
}) {
  useLanguage()
  const [targetId, setTargetId] = useState('')
  const [confirmed, setConfirmed] = useState(false)
  const request = useRequestWorkspaceMove(workspaceId)
  const targets = areas.filter((area) => area.id !== sourceArea.id)
  const target = targets.find((area) => area.id === targetId)

  function submit() {
    if (!target || !confirmed) return
    request.mutate({ targetAreaId: target.id, maintenanceConfirmed: confirmed }, { onSuccess: (result) => onStarted(result.moveId) })
  }

  return <>
    <DialogHeader title={tx('Çalışma alanını taşı')} description={tx('“{0}” çalışma alanını başka bir depolama alanına taşır.', { '0': workspaceName })} />
    <DialogBody>
      <p className="text-sm text-muted-foreground">{tx('Şu anki alan: {0}', { '0': sourceArea.name })}</p>
      <Field label={tx('Hedef depolama alanı')} required hint={tx('Yalnızca etkin ve yeterli boş alanı olan hedefler seçilebilir.')}>
        {(control) => <Select value={targetId || null} onValueChange={(value) => setTargetId(value ?? '')}>
          <SelectTrigger {...control}><SelectValue placeholder={tx('Hedef alan seçin')} /></SelectTrigger>
          <SelectContent>{targets.map((area) => <SelectItem key={area.id} value={area.id} disabled={!canAccept(area)}>
            {area.name}{areaReason(area) ? ` · ${areaReason(area)}` : ` · ${formatBytes(area.capacity.allocatableBytes)}`}
          </SelectItem>)}</SelectContent>
        </Select>}
      </Field>
      {target && !canAccept(target) && <Notice tone="warning">{areaReason(target)}</Notice>}
      <Notice tone="warning" title={tx('Bakım onayı gerekir.')}>
        {tx('Taşıma sırasında çalışma alanı kısa süre hizmet vermez: yeni yedekleme, geri yükleme ve indirme istekleri bekletilir veya reddedilir. Süren aktarımlar en fazla 60 saniye beklenir.')}
      </Notice>
      <CheckField checked={confirmed} onChange={(event) => setConfirmed(event.target.checked)} label={tx('Bu çalışma alanı için bakım penceresini onaylıyorum.')} />
      {request.error && <ErrorNotice error={request.error} />}
    </DialogBody>
    <DialogFooter>
      <Dialog.Close render={<Button type="button" variant="outline" disabled={request.isPending} />}>{tx('Vazgeç')}</Dialog.Close>
      <Button type="button" onClick={submit} disabled={!target || !confirmed || request.isPending}>{request.isPending ? tx('Başlatılıyor…') : tx('Taşımayı başlat')}</Button>
    </DialogFooter>
  </>
}

export function WorkspaceMoveDialog({ workspaceId, workspaceName, sourceArea, areas, moveId: requestedMoveId, onStarted, onClose }: {
  workspaceId: string; workspaceName: string; sourceArea: StorageArea; areas: StorageArea[]
  moveId: string | null; onStarted: (moveId: string) => void; onClose: () => void
}) {
  const [startedMoveId, setStartedMoveId] = useState<string | null>(null)
  const moveId = requestedMoveId ?? startedMoveId
  function started(id: string) {
    setStartedMoveId(id)
    onStarted(id)
  }
  return <Dialog.Root open onOpenChange={(next) => { if (!next) onClose() }}>
    <Dialog.Portal>
      <Dialog.Backdrop className="fixed inset-0 z-40 bg-scrim" />
      <DialogPopup size="lg">
        {moveId === null
          ? <MoveForm workspaceId={workspaceId} workspaceName={workspaceName} sourceArea={sourceArea} areas={areas} onStarted={started} />
          : <MoveProgress moveId={moveId} onClose={onClose} />}
      </DialogPopup>
    </Dialog.Portal>
  </Dialog.Root>
}

export function WorkspaceStorageFacts({ tenantId, tenantName, editable }: { tenantId: string; tenantName: string; editable: boolean }) {
  useLanguage()
  const storage = useWorkspaceStorage(tenantId)
  const [moveOpen, setMoveOpen] = useState(false)
  const [moveId, setMoveId] = useState<string | null>(null)
  const move = useWorkspaceMove(moveId)
  const record = move.data
  const area = storage.area
  const moveActive = moveId !== null && (record === undefined || (record.state !== 'completed' && record.state !== 'failed'))
  const targets = storage.areas.filter((candidate) => candidate.id !== area?.id && canAccept(candidate))

  return <>
    <div className="space-y-3">
      <QueryState forbiddenMessage={platformOnlyMessage} isPending={storage.isPending} error={storage.error}>
        {!area && <Notice tone="warning">{tx('Bu çalışma alanı bir depolama alanına bağlı değil. Taşıma için önce bir alan atanmalı.')}</Notice>}
        {area && <div className="flex flex-wrap items-start justify-between gap-3">
          <div className="min-w-0 space-y-1">
            <div className="flex flex-wrap items-center gap-2">
              <span className="font-medium text-foreground">{tx('Depolama alanı')}: <span>{area.name}</span></span>
              <StatusBadge variant={area.serving ? 'success' : 'warning'}>{area.serving ? tx('Hizmet veriyor') : tx('Kullanılamıyor')}</StatusBadge>
              {!area.enabled && <StatusBadge variant="neutral">{tx('Devre dışı')}</StatusBadge>}
            </div>
            <p className="text-sm text-muted-foreground">{tx('Bu depolama alanındaki çalışma alanı: {0}. Kullanılabilir alan: {1}.', { '0': String(area.workspaceCount), '1': formatBytes(area.capacity.allocatableBytes) })}</p>
          </div>
          {editable && !moveActive && targets.length > 0 && <Button variant="outline" size="sm" onClick={() => setMoveOpen(true)}><HardDrive className="size-3.5" />{tx('Taşı')}</Button>}
        </div>}
      </QueryState>
      {area && <TechnicalDetails items={[
        { label: tx('Çalışma alanı kimliği'), value: tenantId },
        { label: tx('Alan kimliği'), value: area.id },
        { label: tx('Kök klasör'), value: area.rootDirectory },
        { label: tx('Birim kimliği'), value: area.volumeIdentity },
        { label: tx('Toplam (bayt)'), value: area.capacity.totalBytes === null ? '-' : String(area.capacity.totalBytes) },
        { label: tx('Boş (bayt)'), value: area.capacity.freeBytes === null ? '-' : String(area.capacity.freeBytes) },
        { label: tx('Ayrılmış (bayt)'), value: String(area.reservedFreeBytes ?? 0) },
      ]} />}
      {editable && area && targets.length === 0 && <p className="text-sm text-muted-foreground">{tx('Şu anda taşınabilecek başka bir depolama alanı yok.')}</p>}
      {moveId && !moveOpen && <div className="flex flex-wrap items-center justify-between gap-2 rounded-lg border border-border px-3 py-2">
        <div className="flex min-w-0 flex-wrap items-center gap-2 text-sm">
          {record
            ? <>
              <StatusBadge domain="storageMove" status={record.state} />
              <span className="tabular-nums text-foreground">{tx('Kopyalanan: {0} / {1}', { '0': formatBytes(record.copiedBytes), '1': formatBytes(record.totalBytes) })}</span>
            </>
            : <span className="text-muted-foreground">{tx('Taşıma kaydı yükleniyor…')}</span>}
        </div>
        <Button variant="outline" size="sm" onClick={() => setMoveOpen(true)}>{tx('Ayrıntıları aç')}</Button>
      </div>}
    </div>
    {moveOpen && area && <WorkspaceMoveDialog workspaceId={tenantId} workspaceName={tenantName} sourceArea={area} areas={storage.areas}
      moveId={moveId} onStarted={setMoveId} onClose={() => setMoveOpen(false)} />}
  </>
}
