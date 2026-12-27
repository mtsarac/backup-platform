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
    render(<SkippedFilesList skipped={skipped} />)
    expect(screen.getByText('private/key.pem - Okuma izni yok')).toBeInTheDocument()
    expect(screen.getByText('ve 241 dosya daha')).toBeInTheDocument()
    await act(async () => { await changeLanguage('en') })
    expect(screen.getByText('private/key.pem - No read permission')).toBeInTheDocument()
    expect(screen.getByText('and 241 more files')).toBeInTheDocument()
  })

  it('renders nothing when no files were skipped', () => {
    const { container } = render(<><SkippedFilesBadge skipped={null} /><SkippedFilesList skipped={null} /></>)
    expect(container).toBeEmptyDOMElement()
  })
})
