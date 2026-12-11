import { fireEvent, render, screen, within } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import { Bell } from 'lucide-react'
import { describe, expect, it, vi } from 'vitest'
import { SidebarFrame } from './nav'

describe('sidebar footer', () => {
  it('closes the mobile drawer from footer controls only, not from plain footer text', () => {
    const onMobileClose = vi.fn()
    render(<MemoryRouter>
      <SidebarFrame mobileOpen dialogLabel="d" label="nav" brand={{ icon: Bell, title: 't', caption: 'c' }} groups={[]}
        onMobileClose={onMobileClose}
        footer={<><span>PlatformAdmin</span><a href="/account">Hesap</a></>} />
    </MemoryRouter>)
    const dialog = within(screen.getByRole('dialog'))
    fireEvent.click(dialog.getByText('PlatformAdmin'))
    expect(onMobileClose).not.toHaveBeenCalled()
    fireEvent.click(dialog.getByRole('link', { name: 'Hesap' }))
    expect(onMobileClose).toHaveBeenCalledTimes(1)
  })
})
