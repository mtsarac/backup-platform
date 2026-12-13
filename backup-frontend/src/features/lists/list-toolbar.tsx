import type { ReactNode } from 'react'
import { FilterField, Filters } from '@/components/ui/filters'
import { SearchInput } from '@/components/ui/search-input'
import { tx, useLanguage } from '@/lib/i18n'
import type { ListState } from './use-list-state'

export { SEARCH_DEBOUNCE_MS } from '@/components/ui/search-input'

export function ListToolbar({ state, label, search, total, footer, children }: { state: Pick<ListState, 'searchable' | 'search' | 'setSearch' | 'filtering' | 'clear'>; label: string; search?: { label: string; placeholder: string }; total?: number; footer?: ReactNode; children?: ReactNode }) {
  useLanguage()
  return <Filters label={label} onClear={state.filtering && total !== 0 ? state.clear : undefined} footer={footer}>
    {state.searchable && search && <FilterField label={tx('Ara')}>
      <SearchInput value={state.search} onCommit={state.setSearch} label={search.label} placeholder={search.placeholder} />
    </FilterField>}
    {children}
  </Filters>
}
