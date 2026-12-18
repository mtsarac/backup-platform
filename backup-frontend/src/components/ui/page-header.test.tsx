import { useState } from 'react'
import { describe, expect, it } from 'vitest'
import { MemoryRouter, Route, Routes, Link } from 'react-router-dom'
import userEvent from '@testing-library/user-event'
import { render, screen, waitFor, within } from '@/test/render'
import { PageHeader } from './page-header'

describe('PageHeader', () => {
  it('puts the page title in the browser tab title', () => {
    const view = render(<MemoryRouter><PageHeader title="Yedek dosyaları" /></MemoryRouter>)
    expect(document.title).toBe('Yedek dosyaları · backup-platform')
    view.rerender(<MemoryRouter><PageHeader title="Yedekleme geçmişi" /></MemoryRouter>)
    expect(document.title).toBe('Yedekleme geçmişi · backup-platform')
  })

  it('moves focus to the new heading when navigation mounts it, but not on the first load or inside a layout', async () => {
    const user = userEvent.setup()
    const Home = () => <PageHeader title="Ana sayfa" />
    const Agents = () => <PageHeader title="Aracılar" />
    const Layout = () => <><PageHeader title="Yedeklemeler" /><Link to="/b">sekme</Link></>
    render(<MemoryRouter initialEntries={['/a']}><Link to="/c">git</Link><Routes>
      <Route path="/a" element={<Home />} />
      <Route path="/b" element={<Layout />} />
      <Route path="/c" element={<Agents />} />
    </Routes></MemoryRouter>)
    expect(screen.getByRole('heading', { name: 'Ana sayfa' })).not.toHaveFocus()
    await user.click(screen.getByRole('link', { name: 'git' }))
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Aracılar' })).toHaveFocus())
  })

  it('keeps focus on a tab link while the layout heading stays mounted', async () => {
    const user = userEvent.setup()
    const Layout = () => <><PageHeader title="Yedeklemeler" /><Link to="/tab2">sekme</Link><Routes><Route path="/tab2" element={<p>iki</p>} /></Routes></>
    render(<MemoryRouter initialEntries={['/tab1']}><Routes><Route path="/*" element={<Layout />} /></Routes></MemoryRouter>)
    await user.click(screen.getByRole('link', { name: 'sekme' }))
    await screen.findByText('iki')
    expect(screen.getByRole('link', { name: 'sekme' })).toHaveFocus()
  })

  it('has one h1 with breadcrumbs, a meta row and actions', () => {
    render(<MemoryRouter><PageHeader title="Bilgisayarlar" crumbs={[{ label: 'Panel', to: '/' }, { label: 'Bilgisayarlar' }]} meta={<span>Sağlıklı</span>} actions={<button>Ekle</button>} /></MemoryRouter>)
    expect(screen.getAllByRole('heading', { level: 1 })).toHaveLength(1)
    expect(screen.getByRole('link', { name: 'Panel' })).toHaveAttribute('href', '/')
    expect(within(screen.getByRole('navigation', { name: 'Sayfa yolu' })).getByText('Bilgisayarlar').closest('[aria-current="page"]')).toBeInTheDocument()
    expect(screen.getByText('Sağlıklı').parentElement).toHaveAttribute('data-slot', 'page-meta')
    expect(screen.getByRole('button', { name: 'Ekle' })).toBeInTheDocument()
  })

  it('keeps the header while the tabs below it switch', async () => {
    const user = userEvent.setup()
    function Tabs() {
      const [tab, setTab] = useState('Bir')
      return <PageHeader title="Bilgisayarlar" tabs={<button onClick={() => setTab('İki')}>{tab}</button>} />
    }
    render(<MemoryRouter><Tabs /></MemoryRouter>)
    await user.click(screen.getByRole('button', { name: 'Bir' }))
    expect(screen.getByRole('heading', { level: 1, name: 'Bilgisayarlar' })).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'İki' })).toBeInTheDocument()
  })

  it('never links the last crumb, even when it has a target', () => {
    render(<MemoryRouter><PageHeader title="Sunucu" crumbs={[{ label: 'Panel', to: '/' }, { label: 'Sunucu', to: '/servers/1' }]} /></MemoryRouter>)
    expect(screen.getByRole('link', { name: 'Panel' })).toHaveAttribute('href', '/')
    const current = screen.getByText('Sunucu', { selector: '[aria-current="page"]' })
    expect(current.closest('a')).toBeNull()
  })

  it('reaches the crumb links with the keyboard before the page actions', async () => {
    const user = userEvent.setup()
    render(<MemoryRouter><PageHeader title="Sunucu" crumbs={[{ label: 'Panel', to: '/' }, { label: 'Sunucu' }]} actions={<button>Düzenle</button>} /></MemoryRouter>)
    await user.tab()
    expect(screen.getByRole('link', { name: 'Panel' })).toHaveFocus()
    await user.tab()
    expect(screen.getByRole('button', { name: 'Düzenle' })).toHaveFocus()
  })

  it('keeps every full crumb label available when the row is truncated', () => {
    render(<MemoryRouter><PageHeader title="ERP veritabanı" crumbs={[{ label: 'Çalışma alanı', to: '/' }, { label: 'Yedekleme işleri', to: '/jobs' }, { label: 'ERP veritabanı' }]} /></MemoryRouter>)
    for (const label of ['Çalışma alanı', 'Yedekleme işleri', 'ERP veritabanı']) expect(screen.getByTitle(label)).toBeInTheDocument()
  })
})
