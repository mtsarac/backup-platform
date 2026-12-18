import { screen, within } from '@testing-library/react'
import { Route } from 'react-router-dom'
import { describe, expect, it, vi } from 'vitest'
import { axeViolations } from '@/test/axe'
import { PageHeader } from '@/components/ui/page-header'
import { platformAdmin, renderPlatform, tenantOwner } from '@/features/platform/test-utils'
import { AppShell } from './app-shell'
import { PlatformShell } from './platform-shell'

vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => ({ tenantId: 'tenant-a', tenant: { tenantId: 'tenant-a', name: 'Acme' }, switchTenant: vi.fn() }) }))
vi.mock('@/features/notifications/in-app', () => ({ InAppNotifications: () => <button type="button">Bildirimler</button> }))

const tenants = [{ tenantId: 'tenant-a', name: 'Acme' } as never]

describe('Breadcrumb in the content header', () => {
  it('sits in the tenant content header with the sidebar and no platform switch link', async () => {
    const { container } = renderPlatform(<AppShell><PageHeader title="Muhasebe" crumbs={[{ label: 'Yedekleme işleri', to: '/tenants/tenant-a/backup-jobs' }, { label: 'Muhasebe' }]} /></AppShell>,
      { path: '/tenants/tenant-a/backup-jobs/job-a', user: tenantOwner, tenants })
    await screen.findByRole('button', { name: /^Tema: Sistem/ })
    const crumb = screen.getByRole('navigation', { name: 'Sayfa yolu' })
    expect(screen.getByRole('main')).toContainElement(crumb)
    expect(within(crumb).getByRole('link', { name: 'Yedekleme işleri' })).toHaveAttribute('href', '/tenants/tenant-a/backup-jobs')
    expect(within(crumb).getByText('Muhasebe')).toHaveAttribute('aria-current', 'page')
    expect(screen.getByRole('navigation', { name: 'Ana gezinme' })).toBeInTheDocument()
    expect(screen.queryByRole('link', { name: 'Çalışma alanı arayüzüne dön' })).not.toBeInTheDocument()
    expect(await axeViolations(container)).toEqual([])
  })

  it('sits in the platform content header while the one-line platform switch link stays in the sidebar', async () => {
    const { container } = renderPlatform(null, {
      path: '/platform/tenants/tenant-a', user: platformAdmin, tenants,
      routes: <Route element={<PlatformShell />}><Route path="*" element={<PageHeader title="Acme" crumbs={[{ label: 'Platform', to: '/platform' }, { label: 'Çalışma alanları', to: '/platform/tenants' }, { label: 'Acme' }]} />} /></Route>,
    })
    await screen.findByRole('button', { name: /^Tema: Sistem/ })
    const crumb = screen.getByRole('navigation', { name: 'Sayfa yolu' })
    expect(screen.getByRole('main')).toContainElement(crumb)
    expect(within(crumb).getByRole('link', { name: 'Platform' })).toHaveAttribute('href', '/platform')
    expect(within(crumb).getByRole('link', { name: 'Çalışma alanları' })).toHaveAttribute('href', '/platform/tenants')
    expect(within(crumb).getByText('Acme')).toHaveAttribute('aria-current', 'page')
    const switchLink = screen.getAllByRole('link', { name: 'Çalışma alanı arayüzüne dön' })
    expect(switchLink).toHaveLength(1)
    expect(within(screen.getByRole('navigation', { name: 'Platform gezinme menüsü' })).getByRole('link', { name: 'Çalışma alanı arayüzüne dön' })).toBe(switchLink[0])
    expect(within(switchLink[0]!).getByText('Çalışma alanı arayüzüne dön')).toHaveClass('truncate')
    expect(await axeViolations(container)).toEqual([])
  })
})
