import { cleanup, fireEvent, screen, waitFor } from '@testing-library/react'
import { useState } from 'react'
import userEvent from '@testing-library/user-event'
import { render } from '@/test/render'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { ApiError } from '@/lib/api/client'
import { ConfirmDialog } from './confirm-dialog'
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuTrigger } from '@/components/ui/dropdown-menu'

afterEach(cleanup)
const consequence = { what: 'Kanal kalıcı olarak silinir.', who: 'Bu kanala bağlı bildirimler durur.', reversible: 'Hayır, yeniden eklemeniz gerekir.' }

describe('ConfirmDialog', () => {
  it('states what happens, who is affected and whether it can be undone before the action can be taken', () => {
    render(<ConfirmDialog open destructive={false} onClose={() => {}} title="Silinsin mi?" consequence={consequence} pending={false} onConfirm={() => {}} confirmLabel="Sil" />)
    expect(screen.getByRole('alertdialog')).toHaveAccessibleName('Silinsin mi?')
    for (const text of Object.values(consequence)) expect(screen.getByText(text)).toBeInTheDocument()
    expect(screen.getByText('Ne olacak?')).toBeInTheDocument()
    expect(screen.getByText('Kimleri etkiler?')).toBeInTheDocument()
    expect(screen.getByText('Geri alınabilir mi?')).toBeInTheDocument()
  })
  it('closes on an idle Escape and never confirms', async () => {
    const onClose = vi.fn(); const onConfirm = vi.fn()
    render(<ConfirmDialog open destructive={false} onClose={onClose} title="Silinsin mi?" consequence={consequence} pending={false} onConfirm={onConfirm} confirmLabel="Sil" />)
    await userEvent.keyboard('{Escape}')
    expect(onClose).toHaveBeenCalledOnce()
    expect(onConfirm).not.toHaveBeenCalled()
  })
  it('does not dismiss on Escape while pending or on an outside press', async () => {
    const onClose = vi.fn()
    const view = render(<ConfirmDialog open destructive={false} onClose={onClose} title="Silinsin mi?" consequence={consequence} pending onConfirm={() => {}} confirmLabel="Sil" />)
    await userEvent.keyboard('{Escape}')
    fireEvent.pointerDown(document.body)
    fireEvent.click(document.body)
    expect(onClose).not.toHaveBeenCalled()
    view.rerender(<ConfirmDialog open destructive={false} onClose={onClose} title="Silinsin mi?" consequence={consequence} pending={false} onConfirm={() => {}} confirmLabel="Sil" />)
    fireEvent.pointerDown(document.body)
    fireEvent.click(document.body)
    expect(onClose).not.toHaveBeenCalled()
  })
  it('runs the action on confirm and offers cancel with initial focus', async () => {
    const onConfirm = vi.fn(); const onClose = vi.fn()
    render(<ConfirmDialog open destructive={false} onClose={onClose} title="Silinsin mi?" consequence={consequence} pending={false} onConfirm={onConfirm} confirmLabel="Sil" />)
    await waitFor(() => expect(screen.getByRole('button', { name: 'Vazgeç' })).toHaveFocus())
    fireEvent.click(screen.getByRole('button', { name: 'Sil' }))
    expect(onConfirm).toHaveBeenCalledOnce()
  })
  it('does not submit the surrounding form when confirming a portaled dialog', () => {
    const onConfirm = vi.fn()
    const onSubmit = vi.fn(event => event.preventDefault())
    render(<form onSubmit={onSubmit}><ConfirmDialog open destructive={false} onClose={() => {}} title="Silinsin mi?" consequence={consequence} pending={false} onConfirm={onConfirm} confirmLabel="Sil" /></form>)
    fireEvent.click(screen.getByRole('button', { name: 'Sil' }))
    expect(onConfirm).toHaveBeenCalledOnce()
    expect(onSubmit).not.toHaveBeenCalled()
  })
  it('blocks a second confirmation while pending and shows a failure with its next step', () => {
    const onConfirm = vi.fn()
    render(<ConfirmDialog open destructive={false} onClose={() => {}} title="Silinsin mi?" consequence={consequence} pending error={new ApiError(409, { code: 'connection_in_use' })} onConfirm={onConfirm} confirmLabel="Sil" />)
    expect(screen.getByRole('button', { name: 'İşleniyor…' })).toBeDisabled()
    expect(screen.getByRole('alert')).toHaveTextContent('Önce bu bağlantıyı kullanan işleri başka bir depolamaya taşıyın.')
  })
})

describe('ConfirmDialog with a name', () => {
  function open(onConfirm = vi.fn()) {
    render(<ConfirmDialog open destructive={false} onClose={() => {}} title="Silinsin mi?" consequence={consequence} name="Muhasebe" pending={false} onConfirm={onConfirm} confirmLabel="Sil" />)
    return onConfirm
  }
  it('blocks the action until the exact name is typed', () => {
    const onConfirm = open()
    const confirm = screen.getByRole('button', { name: 'Sil' })
    const input = screen.getByRole('textbox', { name: /Muhasebe/ })
    expect(confirm).toBeDisabled()
    for (const wrong of ['muhasebe', 'Muhasebe ', 'Muhaseb', '']) { fireEvent.change(input, { target: { value: wrong } }); expect(confirm).toBeDisabled() }
    fireEvent.click(confirm)
    expect(onConfirm).not.toHaveBeenCalled()
    fireEvent.change(input, { target: { value: 'Muhasebe' } })
    expect(confirm).toBeEnabled()
    fireEvent.click(confirm)
    expect(onConfirm).toHaveBeenCalledOnce()
  })
  it('does not submit a mismatching name with the Enter key', () => {
    const onConfirm = open()
    fireEvent.submit(screen.getByRole('textbox', { name: /Muhasebe/ }))
    expect(onConfirm).not.toHaveBeenCalled()
  })
  it('forgets the typed name when reopened', () => {
    const view = render(<ConfirmDialog open destructive={false} onClose={() => {}} title="t" consequence={consequence} name="Muhasebe" pending={false} onConfirm={() => {}} confirmLabel="Sil" />)
    fireEvent.change(screen.getByRole('textbox', { name: /Muhasebe/ }), { target: { value: 'Muhasebe' } })
    view.rerender(<ConfirmDialog open={false} destructive={false} onClose={() => {}} title="t" consequence={consequence} name="Muhasebe" pending={false} onConfirm={() => {}} confirmLabel="Sil" />)
    view.rerender(<ConfirmDialog open destructive={false} onClose={() => {}} title="t" consequence={consequence} name="Muhasebe" pending={false} onConfirm={() => {}} confirmLabel="Sil" />)
    expect(screen.getByRole('textbox', { name: /Muhasebe/ })).toHaveValue('')
  })
  it('closes on an idle Escape without confirming the typed name', async () => {
    const onClose = vi.fn(); const onConfirm = vi.fn()
    render(<ConfirmDialog open destructive={false} onClose={onClose} title="Silinsin mi?" consequence={consequence} name="Muhasebe" pending={false} onConfirm={onConfirm} confirmLabel="Sil" />)
    await userEvent.keyboard('{Escape}')
    expect(onClose).toHaveBeenCalledOnce()
    expect(onConfirm).not.toHaveBeenCalled()
  })
})

describe('ConfirmDialog keyboard containment', () => {
  it('wraps Tab and Shift+Tab inside the typed-name dialog', async () => {
    render(<ConfirmDialog open destructive={false} onClose={() => {}} title="Silinsin mi?" consequence={consequence} pending={false} onConfirm={() => {}} confirmLabel="Sil" name="kanal" />)
    const input = screen.getByRole('textbox'), cancel = screen.getByRole('button', { name: 'Vazgeç' })
    await waitFor(() => expect(input).toHaveFocus())
    await userEvent.type(input, 'kanal')
    const confirm = screen.getByRole('button', { name: 'Sil' })
    await userEvent.tab(); expect(cancel).toHaveFocus()
    await userEvent.tab(); expect(confirm).toHaveFocus()
    await userEvent.tab(); expect(input).toHaveFocus()
    await userEvent.tab({ shift: true }); expect(confirm).toHaveFocus()
  })
  it('keeps the confirm button red when the action is destructive', () => {
    render(<ConfirmDialog destructive open onClose={() => {}} title="Silinsin mi?" consequence={consequence} pending={false} onConfirm={() => {}} confirmLabel="Sil" />)
    expect(screen.getByRole('button', { name: 'Sil' })).toHaveClass('text-destructive')
  })
  it('returns focus to the control that opened it', async () => {
    function Harness() {
      const [open, setOpen] = useState(false)
      return <><button type="button" onClick={() => setOpen(true)}>Aç</button><ConfirmDialog open={open} destructive={false} onClose={() => setOpen(false)} title="Silinsin mi?" consequence={consequence} pending={false} onConfirm={() => {}} confirmLabel="Sil" /></>
    }
    render(<Harness />)
    const trigger = screen.getByRole('button', { name: 'Aç' })
    await userEvent.click(trigger)
    await waitFor(() => expect(screen.getByRole('alertdialog')).toBeInTheDocument())
    await userEvent.keyboard('{Escape}')
    await waitFor(() => expect(trigger).toHaveFocus())
  })
  it('returns focus to the row menu button when a menu item opened it', async () => {
    function MenuHarness() {
      const [open, setOpen] = useState(false)
      return <>
        <DropdownMenu><DropdownMenuTrigger>Aç</DropdownMenuTrigger><DropdownMenuContent><DropdownMenuItem onClick={() => setOpen(true)}>Sil</DropdownMenuItem></DropdownMenuContent></DropdownMenu>
        <ConfirmDialog open={open} destructive onClose={() => setOpen(false)} title="Silinsin mi?" consequence={consequence} pending={false} onConfirm={() => {}} confirmLabel="Sil" />
      </>
    }
    render(<MenuHarness />)
    const trigger = screen.getByRole('button', { name: 'Aç' })
    await userEvent.click(trigger)
    await userEvent.click(await screen.findByRole('menuitem', { name: 'Sil' }))
    await waitFor(() => expect(screen.getByRole('alertdialog')).toBeInTheDocument())
    await userEvent.keyboard('{Escape}')
    await waitFor(() => expect(trigger).toHaveFocus())
  })
})
