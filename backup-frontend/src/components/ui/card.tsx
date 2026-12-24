import type { ComponentPropsWithoutRef, ElementType } from 'react'
import { cn } from '@/lib/utils'

export const cardClass = 'rounded-lg border bg-card text-card-foreground'

const tones = { default: 'border-border', subtle: 'border-border bg-muted text-foreground', danger: 'border-destructive/30' } as const
const paddings = { none: '', md: 'p-4', lg: 'p-6' } as const

type CardProps<T extends ElementType> = { as?: T; tone?: keyof typeof tones; padding?: keyof typeof paddings } & Omit<ComponentPropsWithoutRef<T>, 'as'>

export function Card<T extends ElementType = 'div'>({ as, tone = 'default', padding = 'md', className, ...props }: CardProps<T>) {
  const Component: ElementType = as ?? 'div'
  return <Component data-slot="card" className={cn(cardClass, tones[tone], paddings[padding], className)} {...props} />
}
