import { tx, useLanguage } from '@/lib/i18n'
import { Button } from '@/components/ui/button'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'
import { StableText } from '@/components/ui/stable-text'

interface PaginationProps {
  page: number
  pageSize: number
  totalCount: number
  onPageChange: (page: number, options?: { replace?: boolean }) => void
  pageSizeOptions?: readonly number[]
  onPageSizeChange?: (size: number) => void
  disabled?: boolean
  label?: string
}

function pageCount(totalCount: number, pageSize: number) {
  return Math.max(1, Math.ceil(totalCount / Math.max(1, pageSize)))
}

function pageItems(page: number, lastPage: number): (number | 'gap')[] {
  const pages = [...new Set([1, lastPage, page - 1, page, page + 1])].filter(item => item >= 1 && item <= lastPage).sort((a, b) => a - b)
  return pages.flatMap((item, index) => index > 0 && item - pages[index - 1]! > 1 ? ['gap', item] : [item])
}

export function Pagination({ page, pageSize, totalCount, onPageChange, pageSizeOptions, onPageSizeChange, disabled = false, label = tx('Sayfalama') }: PaginationProps) {
  useLanguage()
  const lastPage = pageCount(totalCount, pageSize)
  const from = totalCount === 0 ? 0 : (page - 1) * pageSize + 1
  const to = Math.min(page * pageSize, totalCount)
  const size = onPageSizeChange && pageSizeOptions && <div className="flex shrink-0 items-center gap-2">
    <StableText text={tx('Sayfa boyutu')} className="text-muted-foreground" />
    <Select value={String(pageSize)} onValueChange={value => { if (value) onPageSizeChange(Number(value)) }}>
      <SelectTrigger className="w-20" aria-label={tx('Sayfa boyutu')}><SelectValue>{(value: string) => value}</SelectValue></SelectTrigger>
      <SelectContent>{pageSizeOptions.map(option => <SelectItem key={option} value={String(option)}>{option}</SelectItem>)}</SelectContent>
    </Select>
  </div>
  return <nav aria-label={label} className="flex flex-wrap items-center justify-between gap-3 text-sm">
    <span className="text-muted-foreground">{tx('{0}-{1} / {2} kayıt', { '0': from, '1': to, '2': totalCount })}</span>
    <div className="flex flex-wrap items-center gap-3">
      {size}
      <div className="flex items-center gap-1">
        <Button variant="outline" size="sm" disabled={disabled || page <= 1} onClick={() => onPageChange(page - 1)}>{tx('Önceki')}</Button>
        {pageItems(page, lastPage).map((item, index) => item === 'gap'
          ? <span key={`gap-${index}`} aria-hidden="true" className="px-1 text-muted-foreground">…</span>
          : <Button key={item} variant={item === page ? 'secondary' : 'ghost'} size="sm" aria-label={tx('{0}. sayfa', { '0': item })} aria-current={item === page ? 'page' : undefined} disabled={disabled} onClick={() => onPageChange(item)}>{item}</Button>)}
        <Button variant="outline" size="sm" disabled={disabled || page >= lastPage} onClick={() => onPageChange(page + 1)}>{tx('Sonraki')}</Button>
      </div>
    </div>
  </nav>
}
