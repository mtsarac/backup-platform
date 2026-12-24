import { screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it, vi } from 'vitest'
import { renderPlatform } from '@/features/platform/test-utils'
import { setViewport } from '@/test/viewport'
import * as api from './api'
import { PlatformTenantConnections } from './platform-tenant-connections'
import { makeConnection } from './test-fixtures'

vi.mock('./api')

describe('PlatformTenantConnections', () => {
  it('offers adding a target on a large screen only, even with editable left at its default', async () => {
    vi.mocked(api.getPlatformTenantConnections).mockResolvedValue({ items: [] })
    vi.mocked(api.getPlatformProviders).mockResolvedValue({ items: [] })
    setViewport(true)
    const large = renderPlatform(<PlatformTenantConnections tenantId="tenant-a" tenantName="Acme" />)
    expect(await screen.findByRole('button', { name: 'Yönetilen hedef ekle' })).toBeInTheDocument()
    large.unmount()
    setViewport(false)
    renderPlatform(<PlatformTenantConnections tenantId="tenant-a" tenantName="Acme" />)
    await screen.findByText('Depolama bağlantıları')
    expect(screen.queryByRole('button', { name: 'Yönetilen hedef ekle' })).not.toBeInTheDocument()
  })

  it('searches, filters by provider, sorts and pages connections', async () => {
    const rows = [
      makeConnection({ id: 'c1', name: 'Alpha', providerType: 'local', providerDisplayName: 'Local (Agent diski)' }),
      makeConnection({ id: 'c2', name: 'Beta', providerType: 'sftp', providerDisplayName: 'SFTP', isDefault: false }),
      ...Array.from({ length: 25 }, (_, index) => makeConnection({ id: `c${index + 3}`, name: `Depo-${String(index + 1).padStart(2, '0')}`, providerType: 'sftp', providerDisplayName: 'SFTP', isDefault: false })),
    ]
    vi.mocked(api.getPlatformTenantConnections).mockResolvedValue({ items: rows })
    vi.mocked(api.getPlatformProviders).mockResolvedValue({ items: [] })
    setViewport(true)
    renderPlatform(<PlatformTenantConnections tenantId="tenant-a" tenantName="Acme" />)
    await screen.findByRole('table')
    const rowText = () => within(screen.getByRole('table')).getAllByRole('row').slice(1).map(row => row.textContent ?? '')
    expect(rowText()).toHaveLength(25)
    await userEvent.click(screen.getByRole('button', { name: 'Sonraki' }))
    await waitFor(() => expect(rowText()).toHaveLength(2))
    await userEvent.click(screen.getByRole('button', { name: /^Sağlayıcı/ }))
    await userEvent.click(await screen.findByRole('button', { name: 'Yerel yedekleme bilgisayarı diski' }))
    await waitFor(() => expect(rowText()).toHaveLength(1))
    await userEvent.type(screen.getByRole('searchbox', { name: 'Bağlantı ara' }), 'Alpha')
    await waitFor(() => expect(rowText()).toHaveLength(1))
    await userEvent.click(within(screen.getByRole('columnheader', { name: /Bağlantı/ })).getByRole('button'))
    expect(screen.getByRole('columnheader', { name: /Bağlantı/ })).toHaveAttribute('aria-sort', 'descending')
  })
})
