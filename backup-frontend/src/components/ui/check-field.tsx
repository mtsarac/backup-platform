import type { InputHTMLAttributes, ReactNode } from 'react'
import { cn } from '@/lib/utils'

export function CheckField({ label, className, ...input }: { label: ReactNode; className?: string } & Omit<InputHTMLAttributes<HTMLInputElement>, 'type' | 'className'>) {
  return <label className={cn('flex min-h-control items-center gap-3 text-sm text-foreground', className)}>
    <input {...input} type="checkbox" className="size-5 shrink-0 accent-primary" />{label}
  </label>
}
