import { tx, useLanguage } from '@/lib/i18n'
import { useRef, type ReactNode } from 'react'
import { ChevronRight } from 'lucide-react'
import { Link } from 'react-router-dom'
import { usePageTitle } from '@/hooks/use-page-title'
import { useFocusOnNavigation } from '@/hooks/use-focus-on-navigation'
import { StableText } from '@/components/ui/stable-text'

export interface Crumb { label: string; to?: string }
export function Breadcrumbs({ crumbs }: { crumbs: readonly Crumb[] }) {
  useLanguage()
  return <nav aria-label={tx("Sayfa yolu")} className="min-w-0">
    <ol className="flex min-w-0 items-center gap-1 overflow-hidden text-sm text-muted-foreground">
      {crumbs.map((crumb, index) => {
        const label = tx(crumb.label)
        const last = index === crumbs.length - 1
        return <li key={`${crumb.label}-${index}`} className="flex min-w-0 items-center gap-1">
          {index > 0 && <ChevronRight aria-hidden="true" className="size-3.5 shrink-0" />}
          {!last && crumb.to
            ? <Link to={crumb.to} title={label} className="min-w-0 truncate rounded-sm underline-offset-4 hover:text-foreground hover:underline focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-ring">{label}</Link>
            : <span aria-current={last ? 'page' : undefined} title={label} className="min-w-0 truncate">{label}</span>}
        </li>
      })}
    </ol>
  </nav>
}

export function PageHeader({ title, description, crumbs, actions, meta, tabs }: {
  title: ReactNode; description?: ReactNode; crumbs?: readonly Crumb[]; actions?: ReactNode; meta?: ReactNode; tabs?: ReactNode
}) {
  useLanguage()
  usePageTitle(typeof title === 'string' ? title : undefined)
  const heading = useRef<HTMLHeadingElement>(null)
  useFocusOnNavigation(heading)
  return <header className="space-y-2 pb-1">
    {crumbs && crumbs.length > 0 && <Breadcrumbs crumbs={crumbs} />}
    <div className="flex flex-wrap items-start justify-between gap-x-6 gap-y-3">
      <div className="min-w-0 max-w-3xl space-y-1">
        <h1 ref={heading} tabIndex={-1} className="break-words text-2xl font-semibold text-foreground outline-none focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-ring">{title}</h1>
        {description && <p className="line-clamp-2 min-h-10 text-sm text-muted-foreground" title={typeof description === 'string' ? description : undefined}>{description}</p>}
        {meta && <div data-slot="page-meta" className="flex flex-wrap items-center gap-2 pt-1">{meta}</div>}
      </div>
      {actions && <div className="flex shrink-0 flex-wrap items-center justify-end gap-2">{actions}</div>}
    </div>
    {tabs}
  </header>
}
