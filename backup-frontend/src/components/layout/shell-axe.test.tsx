import axe from 'axe-core'
import userEvent from '@testing-library/user-event'
import { screen } from '@testing-library/react'
import { Route } from 'react-router-dom'
import { describe, expect, it, vi } from 'vitest'
import { ThemeProvider } from '@/components/theme-provider'
import { platformAdmin, renderPlatform, tenantOwner } from '@/features/platform/test-utils'
import { AppShell } from './app-shell'
import { PlatformShell } from './platform-shell'

vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => ({ tenantId: 'tenant-a', tenant: { tenantId: 'tenant-a', name: 'Acme' }, switchTenant: vi.fn() }) }))
vi.mock('@/features/notifications/in-app', () => ({ InAppNotifications: () => <button type="button">Bildirimler</button> }))

async function violations(container: HTMLElement) {
  const result = await axe.run(container, { rules: { 'color-contrast': { enabled: false }, region: { enabled: false } } })
  return result.violations.map((v) => `${v.id}: ${v.nodes.map((n) => n.target.join(' ')).join(', ')}`)
}

describe('Shell accessibility', () => {
  it('has no axe violations in the tenant shell', async () => {
    const { container } = renderPlatform(<ThemeProvider><AppShell><h1>Ana sayfa</h1></AppShell></ThemeProvider>, { path: '/tenants/tenant-a', user: tenantOwner, tenants: [{ tenantId: 'tenant-a', name: 'Acme' } as never] })
    await screen.findByRole('button', { name: /^Tema: Sistem/ })
    expect(await violations(container)).toEqual([])
  })

  it('has no axe violations in the platform shell', async () => {
    const { container } = renderPlatform(null, { routes: <Route element={<ThemeProvider><PlatformShell /></ThemeProvider>}><Route path="*" element={<h1>Platform özeti</h1>} /></Route>, user: platformAdmin })
    await screen.findByRole('button', { name: /^Tema: Sistem/ })
    expect(await violations(container)).toEqual([])
  })
  it('puts the skip link first in the tenant shell (#688)', async () => {
    renderPlatform(<ThemeProvider><AppShell><h1>Ana sayfa</h1></AppShell></ThemeProvider>, { path: '/tenants/tenant-a', user: tenantOwner, tenants: [{ tenantId: 'tenant-a', name: 'Acme' } as never] })
    await screen.findByRole('button', { name: /^Tema: Sistem/ })
    await userEvent.tab()
    const skip = screen.getByRole('link', { name: 'Ana içeriğe geç' })
    expect(skip).toHaveFocus()
    expect(skip).toHaveAttribute('href', '#main')
    expect(document.querySelector('main#main')).toHaveAttribute('tabindex', '-1')
  })

  it('puts the skip link first in the platform shell (#688)', async () => {
    renderPlatform(null, { routes: <Route element={<ThemeProvider><PlatformShell /></ThemeProvider>}><Route path="*" element={<h1>Platform özeti</h1>} /></Route>, user: platformAdmin })
    await screen.findByRole('button', { name: /^Tema: Sistem/ })
    await userEvent.tab()
    const skip = screen.getByRole('link', { name: 'Ana içeriğe geç' })
    expect(skip).toHaveFocus()
    expect(skip).toHaveAttribute('href', '#main')
    expect(document.querySelector('main#main')).toHaveAttribute('tabindex', '-1')
  })
})
