import { tx } from '@/lib/i18n'

export const LARGE_SCREEN_QUERY = '(min-width: 1024px)'

export class DesktopRequiredError extends Error {
  constructor() {
    super(tx('Bu işlem için daha geniş bir ekran gerekir. Bilgisayardan açın veya pencereyi genişletin.'))
    this.name = 'DesktopRequiredError'
  }
}

export function isLargeScreen(): boolean {
  return typeof window.matchMedia !== 'function' || window.matchMedia(LARGE_SCREEN_QUERY).matches
}

let activeActions = 0

export function desktopActionInProgress(): boolean {
  return activeActions > 0
}

export function beginDesktopAction(): (() => void) | null {
  if (!isLargeScreen() && !desktopActionInProgress()) return null
  activeActions += 1
  let finished = false
  return () => {
    if (finished) return
    finished = true
    activeActions -= 1
  }
}

export async function runDesktopAction<T>(action: () => Promise<T>): Promise<T> {
  const finish = beginDesktopAction()
  if (!finish) throw new DesktopRequiredError()
  try {
    return await action()
  } finally {
    finish()
  }
}

export const desktopException = { desktopException: true } as const

declare module '@tanstack/react-query' {
  interface Register {
    mutationMeta: { desktopException?: boolean }
  }
}
