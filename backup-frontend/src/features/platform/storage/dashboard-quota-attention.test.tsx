import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import * as storageApi from '@/features/platform/storage/api'
import { usagePage, renderPlatform } from '@/features/platform/test-utils'
import type { QuotaState, StorageUsageRow } from '@/features/storage/types'
import { changeLanguage } from '@/lib/i18n/runtime'
import { DashboardQuotaAttention } from './dashboard-quota-attention'

vi.mock('@/features/platform/storage/api')

function row(name: string, state: QuotaState, used: number, limit = 10_000_000_000, reserved = 0): StorageUsageRow {
  return {
    tenantId: `tenant-${name}`, tenantName: name, plan: null, subscriptionStatus: 'Active', limitBytes: limit, unlimited: false, usedBytes: used, reservedBytes: reserved,
    remainingBytes: Math.max(0, limit - used - reserved), state, warningThreshold: 80, criticalThreshold: 90, accountingMode: 'LogicalArtifactBytes',
    enforcementMode: 'BlockNewBackups', newBackupsAllowed: state !== 'OverQuota', denialCode: null, policy: { policyId: 'p', key: 'default', version: 1 },
    hasUsage: true, usageCurrent: true, calculatedAt: '2026-10-08T12:00:00Z',
  }
}

const byState: Partial<Record<QuotaState, StorageUsageRow[]>> = {
  OverQuota: [row('Over Co', 'OverQuota', 10_500_000_000)],
  Critical: [row('Critical Co', 'Critical', 9_100_000_000)],
  Warning: [row('Warning Co', 'Warning', 7_000_000_000, 10_000_000_000, 1_000_000_000), row('Warning Two', 'Warning', 8_200_000_000)],
}

beforeEach(() => {
  vi.resetAllMocks()
  vi.mocked(storageApi.getStorageUsage).mockImplementation(async (filters) => usagePage(byState[filters.quotaState as QuotaState]! ?? []))
})
afterEach(() => changeLanguage('tr'))

describe('platform quota attention overview', () => {
  it('asks the server for each near or over limit state and lists the tenants most urgent first with usage, limit and percent', async () => {
    renderPlatform(<DashboardQuotaAttention />)

    const rows = await screen.findAllByRole('row')
    const names = rows.slice(1).map((r) => within(r).getAllByRole('cell')[0]!.textContent)
    expect(names).toEqual(['Over Co', 'Critical Co', 'Warning Co', 'Warning Two'])
    expect(vi.mocked(storageApi.getStorageUsage).mock.calls.map(([filters]) => filters.quotaState).sort()).toEqual(['Critical', 'OverQuota', 'Warning'])
    expect(screen.getByText('%100')).toBeInTheDocument()
    expect(screen.getByText('%91')).toBeInTheDocument()
    expect(screen.getByText('%80')).toBeInTheDocument()
    expect(screen.getByText('1 çalışma alanı limiti aştı, 1 kritik, 2 uyarı düzeyinde.')).toBeInTheDocument()
  })

  it('pages through every state without omitting tenants beyond the first page', async () => {
    const warningRows = Array.from({ length: 6 }, (_, index) => row(`Warning ${index + 1}`, 'Warning', 8_000_000_000))
    vi.mocked(storageApi.getStorageUsage).mockImplementation(async (filters) => {
      const items = filters.quotaState === 'Warning' ? warningRows : []
      const page = filters.page ?? 1
      return usagePage(items.slice((page - 1) * 5, page * 5), { page, pageSize: 5, totalCount: items.length })
    })
    renderPlatform(<DashboardQuotaAttention />)
    expect(await screen.findByText('Warning 5')).toBeInTheDocument()
    expect(screen.queryByText('Warning 6')).not.toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Sonraki' }))
    expect(await screen.findByText('Warning 6')).toBeInTheDocument()
  })

  it('says so in plain words when nobody is near a limit', async () => {
    vi.mocked(storageApi.getStorageUsage).mockResolvedValue(usagePage([]))
    renderPlatform(<DashboardQuotaAttention />)
    expect(await screen.findByText('Limite yaklaşan veya limiti aşan çalışma alanı yok.')).toBeInTheDocument()
  })

  it('is available in English', async () => {
    changeLanguage('en')
    renderPlatform(<DashboardQuotaAttention />)
    expect(await screen.findByText('Workspaces near or over their limit')).toBeInTheDocument()
    expect(await screen.findByText('1 over the limit, 1 critical, 2 warning.')).toBeInTheDocument()
    expect(screen.getByRole('columnheader', { name: 'Usage' })).toBeInTheDocument()
  })
})
