import type { InputHTMLAttributes } from 'react'
import { cn } from '@/lib/utils'

export function Switch({ className, ...input }: Omit<InputHTMLAttributes<HTMLInputElement>, 'type'>) {
  return <input {...input} type="checkbox" role="switch" className={cn('relative h-5 w-9 shrink-0 cursor-pointer appearance-none rounded-full bg-input transition-colors before:absolute before:top-0.5 before:left-0.5 before:size-4 before:rounded-full before:bg-background before:transition-transform checked:bg-primary checked:before:translate-x-4 disabled:cursor-not-allowed disabled:opacity-50', className)} />
}
