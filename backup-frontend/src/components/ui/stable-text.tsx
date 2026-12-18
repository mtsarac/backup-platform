import { Children, Fragment, isValidElement, type ReactNode } from 'react'
import { cn } from '@/lib/utils'
import { widestTranslation } from '@/lib/i18n/runtime'

export function StableText({ text, className }: { text: string; className?: string }) {
  const alternative = widestTranslation(text)
  return <span data-slot="stable-text" data-alt={alternative} className={cn('inline-grid min-w-0', className)}>
    <span className="col-start-1 row-start-1 truncate" title={text}>{text}</span>
  </span>
}

export function StableTextChildren({ children }: { children: ReactNode }) {
  return Children.map(children, child => {
    if (typeof child === 'string') {
      const text = child.trim()
      if (!text) return child
      const start = child.indexOf(text)
      return <>{child.slice(0, start)}<StableText text={text} />{child.slice(start + text.length)}</>
    }
    if (isValidElement<{ children?: ReactNode }>(child) && child.type === Fragment) return <StableTextChildren>{child.props.children}</StableTextChildren>
    return child
  })
}
