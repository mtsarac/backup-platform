import { Checkbox as CheckboxPrimitive } from '@base-ui/react/checkbox'
import { Check } from 'lucide-react'
import { cn } from '@/lib/utils'

export function Checkbox({ className, ...props }: CheckboxPrimitive.Root.Props) {
  return <CheckboxPrimitive.Root
    data-slot="checkbox"
    className={cn('group/checkbox inline-flex min-h-control min-w-control shrink-0 items-center justify-center text-primary-foreground outline-none focus-visible:ring-3 focus-visible:ring-inset focus-visible:ring-ring/50 disabled:opacity-50', className)}
    {...props}
  >
    <span aria-hidden="true" className="flex size-4 items-center justify-center rounded-[4px] border border-input bg-transparent transition-colors group-data-[checked]/checkbox:border-primary group-data-[checked]/checkbox:bg-primary">
      <CheckboxPrimitive.Indicator className="flex items-center justify-center">
        <Check aria-hidden="true" className="size-3.5" />
      </CheckboxPrimitive.Indicator>
    </span>
  </CheckboxPrimitive.Root>
}
