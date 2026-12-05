import type { ReactNode } from 'react'
import type { LucideIcon } from 'lucide-react'
import { tx, useLanguage } from '@/lib/i18n'
import { Button } from '@/components/ui/button'

export function EmptyState({ icon: Icon, title, message, action, onClearFilters }: { icon?: LucideIcon; title?: ReactNode; message: ReactNode; action?: ReactNode; onClearFilters?: () => void }) {
  useLanguage()
  return <div className="flex flex-col items-center gap-2 px-4 py-8 text-center md:px-6">
    {Icon && <Icon aria-hidden="true" className="size-5 text-muted-foreground" />}
    {title && <p className="max-w-md font-medium text-foreground">{title}</p>}
    <p className={title ? 'max-w-md text-sm text-muted-foreground' : 'max-w-md font-medium text-foreground'}>{message}</p>
    {onClearFilters ? <Button type="button" variant="outline" onClick={onClearFilters}>{tx("Filtreleri temizle")}</Button> : action}
  </div>
}
