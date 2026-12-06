import userEvent from '@testing-library/user-event'
import { screen, within } from '@testing-library/react'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { ThemeProvider } from '@/components/theme-provider'
import { platformAdmin, renderPlatform } from '@/features/platform/test-utils'
import { TopBar } from './top-bar'

vi.mock('@/features/tenancy/use-tenant', () => ({ useTenant: () => ({ tenantId: 'tenant-a', tenant: { tenantId: 'tenant-a', name: 'Acme' }, switchTenant: vi.fn() }) }))
vi.mock('@/features/notifications/in-app', () => ({ InAppNotifications: () => <button type="button">Bildirimler</button> }))

const renderBar = () => renderPlatform(<ThemeProvider><TopBar onMenuToggle={vi.fn()} /></ThemeProvider>, { tenants: [{ tenantId: 'tenant-a', name: 'Acme' } as never] })

describe('Top bar', () => {
  beforeEach(() => {
    localStorage.clear()
    document.documentElement.removeAttribute('style')
    document.documentElement.className = ''
  })

  it('offers system, light and dark and persists the explicit choice from the keyboard', async () => {
    renderBar()
    const group = screen.getByRole('group', { name: 'Tema' })
    const system = within(group).getByRole('button', { name: 'Sistem teması' })
    expect(system).toHaveAttribute('aria-pressed', 'true')
    const dark = within(group).getByRole('button', { name: 'Koyu tema' })
    dark.focus()
    await userEvent.setup().keyboard('{Enter}')
    expect(document.documentElement).toHaveClass('dark')
    expect(localStorage.getItem('backup-theme')).toBe('dark')
    expect(dark).toHaveAttribute('aria-pressed', 'true')
    expect(system).toHaveAttribute('aria-pressed', 'false')
    await userEvent.click(within(group).getByRole('button', { name: 'Açık tema' }))
    expect(document.documentElement).not.toHaveClass('dark')
    expect(localStorage.getItem('backup-theme')).toBe('light')
    await userEvent.click(system)
    expect(localStorage.getItem('backup-theme')).toBe('system')
  })

  it('opens with the normal text size and theme when display preferences were saved earlier', () => {
    localStorage.setItem('backup-font-scale', '150')
    localStorage.setItem('backup-high-contrast', '1')
    renderBar()
    expect(document.documentElement).not.toHaveClass('hc')
    expect(document.documentElement.style.fontSize).toBe('')
    expect(screen.getByRole('button', { name: 'Sistem teması' })).toHaveAttribute('aria-pressed', 'true')
  })

  it('shows the workspace name without a picker, keeps notification, language and theme controls but no account links, name or sign-out', () => {
    renderPlatform(<ThemeProvider><TopBar onMenuToggle={vi.fn()} /></ThemeProvider>, { tenants: [{ tenantId: 'tenant-a', name: 'Acme' } as never] })
    expect(screen.getByText('Acme')).toBeInTheDocument()
    expect(screen.queryByRole('combobox')).not.toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Bildirimler' })).toBeInTheDocument()
    expect(screen.getByRole('group', { name: 'Tema' })).toBeInTheDocument()
    expect(screen.getByText('Platform yöneticisi')).toBeInTheDocument()
    for (const name of ['Oturumlarım', 'Güvenlik', 'Geçiş anahtarları']) expect(screen.queryByRole('link', { name })).not.toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Çıkış' })).not.toBeInTheDocument()
    expect(screen.queryByText('Platform Operatörü')).not.toBeInTheDocument()
  })

  it('shows no role badge for a tenant user, whose only context is the workspace', () => {
    renderPlatform(<ThemeProvider><TopBar onMenuToggle={vi.fn()} /></ThemeProvider>, { user: { ...platformAdmin, role: 'UserAdmin' }, tenants: [{ tenantId: 'tenant-a', name: 'Acme' } as never] })
    expect(screen.getByText('Acme')).toBeInTheDocument()
    expect(screen.queryByText('Kullanıcı')).not.toBeInTheDocument()
    expect(screen.queryByText('Platform yöneticisi')).not.toBeInTheDocument()
  })
})
