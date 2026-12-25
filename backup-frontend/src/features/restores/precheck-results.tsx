import { tx, useLanguage } from '@/lib/i18n'
import { AlertTriangle, CheckCircle2, MinusCircle, RotateCcw, XCircle, type LucideIcon } from 'lucide-react'
import { Link } from 'react-router-dom'
import { DataList } from '@/components/data/data-list'
import { Disclosure } from '@/components/ui/disclosure'
import type { Column } from '@/components/data/data-list'
import { StatusBadge } from '@/components/ui/status-badge'
import { Button } from '@/components/ui/button'
import { buttonVariants } from '@/components/ui/button-variants'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { Fact, Facts } from '@/components/ui/section'
import { TechnicalDetails } from '@/components/ui/technical-details'
import { dedupeChecks, precheckLabel, precheckWarningText, technicalChecks } from './presentation'
import type { RestorePreCheckItem, RestoreView } from './types'
import { useTenant } from '@/features/tenancy/use-tenant'
import { actionLabel, describeFailure, failureMessage } from '@/lib/api/failure-messages'

type PrecheckItem = RestorePreCheckItem

const checkStatus: Record<string, { label: string; icon: LucideIcon; className: string }> = {
  Passed: { get label() { return tx("Geçti") }, icon: CheckCircle2, className: 'text-success' },
  Warning: { get label() { return tx("Uyarı") }, icon: AlertTriangle, className: 'text-warning' },
  Failed: { get label() { return tx("Başarısız") }, icon: XCircle, className: 'text-error' },
  Skipped: { get label() { return tx("Atlandı") }, icon: MinusCircle, className: 'text-muted-foreground' },
}

const columns: Column<PrecheckItem>[] = [
  { key: 'check', get header() { return tx("Kontrol") }, wrap: true, render: (item) => <span className="text-foreground">{precheckLabel(item.checkId)}</span> },
  { key: 'status', card: 'status', get header() { return tx("Sonuç") }, render: (item) => {
    const { label, icon: Icon, className } = checkStatus[item.status]!
    return <span className={`inline-flex items-center gap-1.5 font-medium ${className}`}><Icon aria-hidden="true" className="size-4" />{tx(label)}</span>
  } },
  { key: 'message', get header() { return tx("Açıklama") }, wrap: true, render: (item) => <span className="text-muted-foreground">{item.status === 'Failed' ? failureMessage(item.reasonCode, 'restore') : item.status === 'Warning' ? precheckWarningText(item) : item.status === 'Skipped' ? tx('Önceki bir kontrol başarısız olduğu için değerlendirilmedi.') : ''}</span> },
]

function failureCodeOf(data: RestoreView, items: PrecheckItem[]): string | null {
  const reasons = items.filter((item) => item.status === 'Failed').map((item) => item.reasonCode)
  return [...reasons, data.failureCode].find((code) => code && describeFailure(code).certificateUntrusted) || reasons.find(Boolean) || data.failureCode
}

export function PrecheckResults({ data, failed, passed, onRecheck, recheckDisabled, fileArchive = false, trust, compact = false }: {
  data: RestoreView; failed: boolean; passed: boolean; onRecheck: () => void; recheckDisabled: boolean; fileArchive?: boolean
  trust?: { note: string; onConfirm: () => void; pending?: boolean }
  compact?: boolean
}) {
  useLanguage()
  const { tenantId } = useTenant()
  const items = dedupeChecks(data.result?.preCheck ?? [])
  const code = failureCodeOf(data, items)
  const failure = code ? describeFailure(code, 'restore') : undefined
  const destination = failure?.actionKind === 'checkComputer' ? `/tenants/${tenantId}/agents/${data.agentId}` : failure?.actionKind === 'manageStorage' ? `/tenants/${tenantId}/storage` : undefined
  const warnings = items.filter((item) => item.status === 'Warning')
  const source = data.result?.sourceBackup
  const attention = ['Failed', 'Warning', 'Skipped'].flatMap((status) => items.filter((item) => item.status === status))
  const settled = items.filter((item) => !attention.includes(item))
  const list = (rows: PrecheckItem[]) => <DataList rows={rows} columns={columns} keyExtractor={(item) => `${item.checkId}:${item.reasonCode}:${item.status}:${items.indexOf(item)}`} emptyMessage={tx("Henüz kontrol sonucu bildirilmedi.")} />
  const details = <>
    {(attention.length > 0 || items.length === 0) && list(attention)}
    {(settled.length > 0 || source) && <Disclosure title={tx("Geçen kontroller ({0})", { "0": settled.length })}><div className="space-y-4">
      {settled.length > 0 && list(settled)}
      {source && <Facts columns={2}>
        <Fact label={fileArchive ? tx('Dosya kaynağı referansı') : tx("Kaynak Database")}>{source.databaseName}</Fact>
        {!fileArchive && <Fact label={tx("Hedef Database motoru sürümü")}>{data.result?.targetServer?.version ?? tx('Bilinmiyor')}</Fact>}
        <Fact label={tx("Yedek doğrulandı")}>{data.result?.backupVerified ? tx('Evet') : tx('Hayır')}</Fact>
        <Fact label={tx("Yedek dosyasının bütünlüğü doğrulandı")}>{data.result?.checksumVerified ? tx('Evet') : tx('Hayır')}</Fact>
      </Facts>}
    </div></Disclosure>}
    <TechnicalDetails items={technicalChecks(items)} />
  </>
  return <div className="space-y-4">
    <div className="flex flex-wrap items-center justify-between gap-3">
      <div className="flex items-center gap-2"><span className="font-medium text-foreground">{tx("Durum:")}</span><StatusBadge status={data.status} /></div>
      <Button variant="outline" size="sm" onClick={onRecheck} disabled={recheckDisabled}><RotateCcw aria-hidden="true" className="size-4" />{tx("Yeniden kontrol et")}</Button>
    </div>
    {failed && <ErrorNotice title={tx("Ön kontrol başarısız oldu! Restore başlatılamaz.")} {...(failure ?? { what: tx('Aşağıdaki kontrollerden en az biri başarısız oldu. Hataları giderdikten sonra tekrar deneyin.'), dataImpact: fileArchive ? tx('Geri yükleme başlamadı; hedefteki dosyalar değişmedi.') : tx('Geri yükleme başlamadı; hedef veritabanı değişmedi.'), action: tx('Başarısız kontrolleri giderip ön kontrolü yeniden çalıştırın.'), technical: [] })} control={destination && failure?.actionKind ? <Link className={buttonVariants({ variant: 'outline' })} to={destination}>{actionLabel(failure.actionKind)}</Link> : undefined} technical={[]} trust={trust} />}
    {passed && warnings.length > 0 && <Notice tone="warning" title={tx("Ön kontrol uyarılarla geçti.")}>{tx("Aşağıdaki uyarıları inceleyerek devam edebilirsiniz.")}</Notice>}
    {passed && warnings.length === 0 && <Notice tone="success" title={tx("Tüm ön kontroller başarıyla tamamlandı. Geri yükleme güvenle başlatılabilir.")} />}
    {compact ? <Disclosure title={tx("Kontrol ayrıntıları")}>{details}</Disclosure> : details}
  </div>
}
