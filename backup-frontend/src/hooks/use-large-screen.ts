import { useCallback, useRef, useSyncExternalStore } from 'react'
import { LARGE_SCREEN_QUERY } from '@/lib/desktop-only'

const WIDE_SCREEN = '(min-width: 1280px)'

function subscribe(query: string, onChange: () => void) {
  const media = window.matchMedia(query)
  media.addEventListener('change', onChange)
  return () => media.removeEventListener('change', onChange)
}


export function useMediaQuery(query: string) {
  const subscribeTo = useCallback((onChange: () => void) => subscribe(query, onChange), [query])
  const getSnapshot = useCallback(() => typeof window.matchMedia !== 'function' || window.matchMedia(query).matches, [query])
  return useSyncExternalStore(typeof window.matchMedia === 'function' ? subscribeTo : () => () => undefined, getSnapshot)
}

export function useLargeScreen() {
  return useMediaQuery(LARGE_SCREEN_QUERY)
}

export function useWideScreen() {
  return useMediaQuery(WIDE_SCREEN)
}

export function useDesktopPage() {
  const large = useLargeScreen()
  const available = useRef(large)
  if (large) available.current = true
  return { large, available: available.current }
}
