import { Children, Fragment, cloneElement, isValidElement, type ReactNode } from 'react'
import { cn } from '@/lib/utils'
import { widestTranslation } from '@/lib/i18n/runtime'
import { TooltipText } from './tooltip-text'

export function StableText({ text, className }: { text: string; className?: string }) {
  const alternative = widestTranslation(text)
  return <span data-slot="stable-text" data-alt={alternative} className={cn('inline-grid min-w-0', className)}>
    <TooltipText text={text} className="col-start-1 row-start-1 w-full truncate" />
  </span>
}

function hasText(nodes: ReactNode): boolean {
  return Children.toArray(nodes).some(node => typeof node === 'string'
    || (isValidElement<{ children?: ReactNode }>(node) && hasText(node.props.children)))
}

function stabilize(nodes: ReactNode): ReactNode {
  return Children.map(nodes, child => {
    if (typeof child === 'string') {
      const text = child.trim()
      if (!text) return child
      const start = child.indexOf(text)
      return <>{child.slice(0, start)}<StableText text={text} />{child.slice(start + text.length)}</>
    }
    if (isValidElement<{ children?: ReactNode; 'data-slot'?: string }>(child)) {
      if (child.type === Fragment) return stabilize(child.props.children)
      if (child.props['data-slot'] === 'button' || child.props['data-slot'] === 'stable-text' || !hasText(child.props.children)) return child
      return cloneElement(child, undefined, stabilize(child.props.children))
    }
    return child
  })
}

export function StableTextChildren({ children }: { children: ReactNode }) {
  return stabilize(children)
}
