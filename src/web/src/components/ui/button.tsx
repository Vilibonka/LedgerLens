import type { ComponentProps } from "react"
import { cn } from "@/lib/utils"

export function Button({ className, ...props }: ComponentProps<"button">) {
  return (
    <button
      data-slot="button"
      className={cn(
        "inline-flex h-9 shrink-0 items-center justify-center rounded-md border border-input bg-background px-4 text-sm font-medium shadow-xs transition-colors hover:bg-accent hover:text-accent-foreground focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-ring",
        className,
      )}
      {...props}
    />
  )
}
