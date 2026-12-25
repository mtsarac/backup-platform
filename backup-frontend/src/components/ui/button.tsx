import { Button as ButtonPrimitive } from "@base-ui/react/button"
import { type VariantProps } from "class-variance-authority"
import { cn } from "@/lib/utils"
import { buttonVariants } from "./button-variants"
import { StableTextChildren } from "./stable-text"

function Button({
  className,
  variant = "default",
  size = "default",
  wrap = false,
  children,
  ...props
}: ButtonPrimitive.Props & VariantProps<typeof buttonVariants> & { wrap?: boolean }) {
  return (
    <ButtonPrimitive
      data-slot="button"
      className={cn(buttonVariants({ variant, size, className }), wrap && "h-auto whitespace-normal")}
      {...props}
    >{wrap ? children : <StableTextChildren>{children}</StableTextChildren>}</ButtonPrimitive>
  )
}

export { Button }
