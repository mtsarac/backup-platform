import { useEffect, useRef, type RefObject } from 'react'
import { useLocation } from 'react-router-dom'

let lastPath: string | undefined

export function resetFocusOnNavigation() { lastPath = undefined }

export function useFocusOnNavigation(target: RefObject<HTMLElement | null>) {
  const { pathname } = useLocation()
  const mountedAt = useRef(pathname)
  useEffect(() => {
    if (lastPath !== undefined && lastPath !== mountedAt.current) target.current?.focus()
    lastPath = mountedAt.current
  }, [target])
}
