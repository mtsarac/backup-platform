import { ApiError } from '@/lib/api/client'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import * as storageApi from '@/features/platform/storage/api'
import { usagePage, renderPlatform } from '@/features/platform/test-utils'
import type { QuotaState, StorageUsageRow } from '@/features/storage/types'
import { changeLanguage } from '@/lib/i18n/runtime'
import { DashboardStorageTable } from './dashboard-storage-table'

vi.mock('@/features/platform/storage/api')

function row(name: string, state: QuotaState, used: number, limit = 10_000_000_000, reserved = 0): StorageUsageRow {
  return {
    tenantId: `tenant-${name}`, tenantName: name, plan: null, subscriptionStatus: 'Active', limitBytes: limit, unlimited: false, usedBytes: used, reservedBytes: reserved,
    remainingBytes: Math.max(0, limit - used - reserved), state, warningThreshold: 80, criticalThreshold: 90, accountingMode: 'LogicalArtifactBytes',
    enforcementMode: 'BlockNewBackups', newBackupsAllowed: state !== 'OverQuota', denialCode: null, policy: { policyId: 'p', key: 'default', version: 1 },
    hasUsage: true, usageCurrent: true, calculatedAt: '2026-10-08T12:00:00Z',
  }
}

const rows = [
  row('Over Co', 'OverQuota', 10_500_000_000),
  row('Critical Co', 'Critical', 9_100_000_000),
  row('Warning Co', 'Warning', 7_000_000_000, 10_000_000_000, 1_000_000_000),
]

beforeEach(() => {
  vi.resetAllMocks()
  vi.mocked(storageApi.getStorageUsage).mockResolvedValue(usagePage(rows, { totalCount: 60 }))
})
afterEach(() => changeLanguage('tr'))

describe('platform quota attention overview', () => {
  it('reads the attention rows from one shared table with search, filter, sort and paging', async () => {
    renderPlatform(<DashboardStorageTable attention />)
    const section = await screen.findByRole('region', { name: 'Limite yakın ve limiti aşan çalışma alanları' })
    const table = await within(section).findByRole('table', { name: 'Kota durumu' })
    expect(await within(table).findByText('Over Co')).toBeInTheDocument()
    expect(within(table).getByText('Critical Co')).toBeInTheDocument()
    expect(within(table).getByText('Warning Co')).toBeInTheDocument()
    expect(storageApi.getStorageUsage).toHaveBeenCalledWith({ needsAttention: true, page: 1, pageSize: 3 }, expect.any(AbortSignal))
    expect(within(section).getByText('1-3 / 60 kayıt')).toBeInTheDocument()
    await userEvent.click(within(table).getByRole('button', { name: /^Kota durumu/ }))
    await waitFor(() => expect(storageApi.getStorageUsage).toHaveBeenCalledWith({ needsAttention: true, page: 1, pageSize: 3, sort: 'state', dir: 'asc' }, expect.any(AbortSignal)))
    await userEvent.click(within(section).getByRole('button', { name: /^Kota durumu: Tümü/ }))
    await userEvent.click(await screen.findByRole('button', { name: 'Kota doldu' }))
    await waitFor(() => expect(storageApi.getStorageUsage).toHaveBeenCalledWith({ needsAttention: true, page: 1, pageSize: 3, sort: 'state', dir: 'asc', quotaState: 'OverQuota' }, expect.any(AbortSignal)))
    await userEvent.type(within(section).getByRole('searchbox', { name: 'Çalışma alanı ara' }), 'over')
    await waitFor(() => expect(storageApi.getStorageUsage).toHaveBeenCalledWith(expect.objectContaining({ needsAttention: true, search: 'over', page: 1, pageSize: 3 }), expect.any(AbortSignal)))
    await userEvent.click(within(section).getByRole('button', { name: 'Sonraki' }))
    await waitFor(() => expect(storageApi.getStorageUsage).toHaveBeenCalledWith(expect.objectContaining({ needsAttention: true, search: 'over', page: 2, pageSize: 3 }), expect.any(AbortSignal)))
  })

  it('says so in plain words when nobody is near a limit', async () => {
    vi.mocked(storageApi.getStorageUsage).mockResolvedValue(usagePage([]))
    renderPlatform(<DashboardStorageTable attention />)
    expect(await screen.findByText('Limite yaklaşan veya limiti aşan çalışma alanı yok.')).toBeInTheDocument()
  })

  it('is available in English', async () => {
    changeLanguage('en')
    renderPlatform(<DashboardStorageTable attention />)
    expect(await screen.findByText('Workspaces near or over their limit')).toBeInTheDocument()
    expect(await screen.findByRole('table', { name: 'Quota status' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: /^Quota status: All/ })).toBeInTheDocument()
  })

  it('shows missing access as missing access', async () => {
    vi.mocked(storageApi.getStorageUsage).mockRejectedValue(new ApiError(403))
    renderPlatform(<DashboardStorageTable attention />)
    expect(await screen.findByText('Bu alan yalnızca platform yöneticileri içindir.')).toBeInTheDocument()
  })
})
