import { act, render, screen } from '@testing-library/react'
import axe from 'axe-core'
import { afterEach, describe, expect, it } from 'vitest'
import { changeLanguage } from '@/lib/i18n/runtime'
import { SkippedFilesBadge, SkippedFilesList } from './skipped-files'

afterEach(() => { void changeLanguage('tr') })

const skipped = {
  count: 243,
  items: [
    { path: 'private/key.pem', reason: 'AccessDenied' },
    { path: 'docs/lock.bin', reason: 'Locked' },
  ],
}

describe('skipped files presentation', () => {
  it('shows the warning badge and count in Turkish and English', async () => {
    const { container } = render(<SkippedFilesBadge skipped={skipped} />)
    expect(screen.getByText('Uyarılı')).toBeInTheDocument()
    expect(screen.getByText('243 dosya alınamadı')).toBeInTheDocument()
    expect((await axe.run(container, { rules: { 'color-contrast': { enabled: false }, region: { enabled: false } } })).violations).toEqual([])
    await act(async () => { await changeLanguage('en') })
    expect(screen.getByText('Completed with warnings')).toBeInTheDocument()
    expect(screen.getByText('243 files could not be backed up')).toBeInTheDocument()
  })

  it('lists paths with reasons and the remaining count in Turkish and English', async () => {
    const { container } = render(<SkippedFilesList skipped={skipped} />)
    expect(screen.getByText('private/key.pem - Okuma izni yok')).toBeInTheDocument()
    expect(screen.getByText('ve 241 dosya daha')).toBeInTheDocument()
    expect((await axe.run(container, { rules: { 'color-contrast': { enabled: false }, region: { enabled: false } } })).violations).toEqual([])
    await act(async () => { await changeLanguage('en') })
    expect(screen.getByText('private/key.pem - No read permission')).toBeInTheDocument()
    expect(screen.getByText('and 241 more files')).toBeInTheDocument()
  })

  it('uses singular English grammar, formats counts and maps every reason', async () => {
    const { rerender } = render(<SkippedFilesBadge skipped={{ count: 1, items: [] }} />)
    await act(async () => { await changeLanguage('en') })
    expect(screen.getByText('1 file could not be backed up')).toBeInTheDocument()
    rerender(<SkippedFilesList skipped={{ count: 1, items: [{ path: 'docs/x', reason: 'Other' }] }} />)
    expect(screen.getByText('docs/x - Could not be read')).toBeInTheDocument()
    expect(screen.queryByText(/more file/)).not.toBeInTheDocument()
    const reasons = ['AccessDenied', 'Locked', 'Vanished', 'Changed', 'InvalidName', 'FolderAccessDenied', 'Other'] as const
    rerender(<SkippedFilesList skipped={{ count: 7000, items: reasons.map((reason, index) => ({ path: `p${index}`, reason })) }} />)
    expect(screen.getByText('7,000 files could not be backed up')).toBeInTheDocument()
    expect(screen.getByText('and 6,993 more files')).toBeInTheDocument()
    expect(screen.getByText('p0 - No read permission')).toBeInTheDocument()
    expect(screen.getByText('p1 - In use by another program')).toBeInTheDocument()
    expect(screen.getByText('p2 - Deleted during the backup')).toBeInTheDocument()
    expect(screen.getByText('p3 - Changed during the backup')).toBeInTheDocument()
    expect(screen.getByText('p4 - Name cannot be stored in the archive')).toBeInTheDocument()
    expect(screen.getByText('p5 - The whole folder could not be backed up')).toBeInTheDocument()
    expect(screen.getByText('p6 - Could not be read')).toBeInTheDocument()
  })

  it('renders nothing when no files were skipped', () => {
    const { container } = render(<><SkippedFilesBadge skipped={null} /><SkippedFilesList skipped={null} /></>)
    expect(container).toBeEmptyDOMElement()
  })
})
