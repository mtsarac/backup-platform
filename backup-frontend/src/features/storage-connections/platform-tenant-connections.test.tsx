import { screen } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import { renderPlatform } from '@/features/platform/test-utils'
import { setViewport } from '@/test/viewport'
import * as api from './api'
import { PlatformTenantConnections } from './platform-tenant-connections'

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
})
