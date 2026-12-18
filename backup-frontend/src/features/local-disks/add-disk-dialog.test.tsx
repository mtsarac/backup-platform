import { screen, waitFor } from '@testing-library/react'
import { render } from '@/test/render'
import userEvent from '@testing-library/user-event'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import * as api from './api'
import { AddDiskDialog } from './add-disk-dialog'

vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => ({ tenantId: 'tenant-a' }) }))
vi.mock('./api')
vi.mock('@/features/file-browsing/folder-picker', () => ({
  FolderPicker: ({ onPick }: { onPick: (path: string | null) => void }) => <button type="button" onClick={() => onPick('/backup')}>Klasör seç</button>,
}))

beforeEach(() => vi.resetAllMocks())

describe('AddDiskDialog', () => {
  it('creates the disk on the computer the wizard selected', async () => {
    const disk = { id: 'disk-new', name: 'Yedek diski', agentId: 'agent-a', path: '/backup', totalBytes: null, freeBytes: null, capacityStatus: 'CapacityUnavailable' }
    vi.mocked(api.createLocalDisk).mockResolvedValue(disk)
    const onCreated = vi.fn()
    const onClose = vi.fn()
    const client = new QueryClient({ defaultOptions: { mutations: { retry: false } } })
    render(<QueryClientProvider client={client}><AddDiskDialog agentId="agent-a" isWindows={false} onClose={onClose} onCreated={onCreated} /></QueryClientProvider>)
    await userEvent.type(screen.getByLabelText(/Disk adı/), 'Yedek diski')
    await userEvent.click(screen.getByRole('button', { name: 'Klasör seç' }))
    await userEvent.click(screen.getByRole('button', { name: 'Diski ekle' }))
    await waitFor(() => expect(api.createLocalDisk).toHaveBeenCalledWith('tenant-a', 'agent-a', { name: 'Yedek diski', path: '/backup' }))
    await waitFor(() => expect(onCreated).toHaveBeenCalledWith(disk))
    expect(onClose).toHaveBeenCalled()
  })
})
