import { fireEvent, screen, waitFor } from '@testing-library/react'
import { render } from '@/test/render'
import { axeViolations } from '@/test/axe'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { MemoryRouter } from 'react-router-dom'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { RetentionSection } from './retention-section'
import * as hooks from './hooks'

vi.mock('./hooks')

const retention = { retentionDays: 365, defaultRetentionDays: 365, minRetentionDays: 1, maxRetentionDays: 36500, updatedAtUtc: null }

beforeEach(() => {
  vi.clearAllMocks()
  vi.mocked(hooks.useAuditRetention).mockReturnValue({ data: retention, isPending: false, error: null } as never)
  vi.mocked(hooks.useUpdateAuditRetention).mockReturnValue({ mutate: vi.fn(), isPending: false, isSuccess: false } as never)
})

describe('audit retention section', () => {
  it('shows the current retention and saves a new value', async () => {
    const mutate = vi.fn()
    vi.mocked(hooks.useUpdateAuditRetention).mockReturnValue({ mutate, isPending: false, isSuccess: false } as never)
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter><RetentionSection /></MemoryRouter></QueryClientProvider>)
    expect(await screen.findByDisplayValue('365')).toBeInTheDocument()
    fireEvent.change(screen.getByLabelText('Saklama süresi (gün)'), { target: { value: '180' } })
    fireEvent.click(screen.getByRole('button', { name: 'Saklama süresini kaydet' }))
    await waitFor(() => expect(mutate).toHaveBeenCalledWith(180, expect.anything()))
    expect(await axeViolations(document.body)).toEqual([])
  })

  it('rejects an out-of-range value with a field message', async () => {
    render(<QueryClientProvider client={new QueryClient()}><MemoryRouter><RetentionSection /></MemoryRouter></QueryClientProvider>)
    fireEvent.change(await screen.findByLabelText('Saklama süresi (gün)'), { target: { value: '0' } })
    fireEvent.click(screen.getByRole('button', { name: 'Saklama süresini kaydet' }))
    expect(await screen.findByText(/en az 1 gün/)).toBeInTheDocument()
  })
})
