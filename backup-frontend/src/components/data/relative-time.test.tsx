import { afterEach, describe, expect, it, vi } from 'vitest'
import { act, cleanup, screen } from '@testing-library/react'
import { render } from '@/test/render'
import { RelativeTime } from './relative-time'

afterEach(() => {
  cleanup()
  vi.useRealTimers()
})

describe('RelativeTime', () => {
  it('advances from now as time passes without a parent re-render', () => {
    vi.useFakeTimers()
    const start = new Date('2026-12-25T12:00:00Z')
    vi.setSystemTime(start)
    render(<RelativeTime value={start.toISOString()} />)
    expect(screen.getByText('şimdi')).toBeInTheDocument()

    act(() => {
      vi.advanceTimersByTime(65_000)
    })
    expect(screen.getByText('1 dakika önce')).toBeInTheDocument()
  })
})
