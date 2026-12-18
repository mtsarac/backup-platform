import { useSyncExternalStore } from 'react'

const LARGE_SCREEN = '(min-width: 1024px)'
const WIDE_SCREEN = '(min-width: 1280px)'

function subscribe(query: string, onChange: () => void) {
  const media = window.matchMedia(query)
  media.addEventListener('change', onChange)
  return () => media.removeEventListener('change', onChange)
}

export function useMediaQuery(query: string) {
  return useSyncExternalStore(
    typeof window.matchMedia === 'function' ? onChange => subscribe(query, onChange) : () => () => undefined,
    () => typeof window.matchMedia !== 'function' || window.matchMedia(query).matches,
  )
}

export function useLargeScreen() {
  return useMediaQuery(LARGE_SCREEN)
}

export function useWideScreen() {
  return useMediaQuery(WIDE_SCREEN)
}
