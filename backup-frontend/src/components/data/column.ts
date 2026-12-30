import type { ReactNode } from 'react'

export type CardRole = 'title' | 'status' | 'actions' | 'hidden'

export interface Column<T> {
  readonly key: string
  readonly header: ReactNode
  readonly render: (row: T) => ReactNode
  readonly wrap?: boolean
  readonly selfLabeled?: boolean
  readonly card?: CardRole
  readonly sortable?: boolean
  readonly numeric?: boolean
  readonly hideBelowWide?: boolean
  readonly hiddenByDefault?: boolean
  readonly width?: string
}

export type SortDirection = 'asc' | 'desc'
export interface SortState { key: string; direction: SortDirection; first: Record<string, SortDirection>; onChange: (key: string, direction: SortDirection) => void }
