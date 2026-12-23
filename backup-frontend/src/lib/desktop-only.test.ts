import { describe, expect, it, vi } from 'vitest'
import type { QueryClient } from '@tanstack/react-query'
import { DesktopRequiredError, desktopException, runDesktopAction } from './desktop-only'
import { createQueryClient } from './query-client'
import { setViewportWidth } from '@/test/viewport'

function mutation(client: QueryClient, meta?: { desktopException?: boolean }) {
  const fn = vi.fn(() => Promise.resolve('done'))
  const built = client.getMutationCache().build(client, { mutationFn: fn, meta })
  return { fn, built }
}

describe('desktop-only mutations', () => {
  it('runs a mutation at 1024 px', async () => {
    setViewportWidth(1024)
    const client = createQueryClient()
    const { fn, built } = mutation(client)
    await expect(built.execute(undefined)).resolves.toBe('done')
    expect(fn).toHaveBeenCalledOnce()
  })

  it('refuses a mutation at 1023 px without calling it', async () => {
    setViewportWidth(1023)
    const client = createQueryClient()
    const { fn, built } = mutation(client)
    await expect(built.execute(undefined)).rejects.toBeInstanceOf(DesktopRequiredError)
    expect(fn).not.toHaveBeenCalled()
  })

  it('runs a mutation marked as an exception at 1023 px', async () => {
    setViewportWidth(1023)
    const client = createQueryClient()
    const { fn, built } = mutation(client, desktopException)
    await expect(built.execute(undefined)).resolves.toBe('done')
    expect(fn).toHaveBeenCalledOnce()
  })

  it('finishes every request of an action that started at 1024 px', async () => {
    setViewportWidth(1024)
    const client = createQueryClient()
    const first = mutation(client)
    const second = mutation(client)
    await runDesktopAction(async () => {
      await first.built.execute(undefined)
      setViewportWidth(1023)
      await second.built.execute(undefined)
    })
    expect(first.fn).toHaveBeenCalledOnce()
    expect(second.fn).toHaveBeenCalledOnce()
  })

  it('refuses to start an action at 1023 px', async () => {
    setViewportWidth(1023)
    const action = vi.fn(() => Promise.resolve())
    await expect(runDesktopAction(action)).rejects.toBeInstanceOf(DesktopRequiredError)
    expect(action).not.toHaveBeenCalled()
  })
})
