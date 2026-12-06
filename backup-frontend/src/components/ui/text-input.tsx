import type { ComponentProps } from 'react'
import { controlClass } from '@/components/ui/form-styles'
import { cn } from '@/lib/utils'

export function TextInput({ className, type = 'text', ...props }: ComponentProps<'input'>) {
  return <input type={type} className={cn('w-full', controlClass, className)} {...props} />
}

export function TextArea({ className, ...props }: ComponentProps<'textarea'>) {
  return <textarea className={cn('w-full', controlClass, className)} {...props} />
}

export function Select({ className, ...props }: ComponentProps<'select'>) {
  return <select className={cn('w-full', controlClass, className)} {...props} />
}
