import { useState } from 'react'
import { fireEvent, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import axe from 'axe-core'
import { render } from '@/test/render'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { initialValues } from '@/features/backup-jobs/job-form-values'
import { setFeatureFlags } from '@/features/feature-flags/feature-flags'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { validateStep } from '@/features/backup-jobs/job-wizard-model'
import type { BackupConfiguration } from '@/features/backup-jobs/types'
import type { JobFormState } from '@/features/backup-jobs/use-job-form'
import { DatabaseSourceGroup, SourceStep } from './source-step'

afterEach(() => setFeatureFlags({}))

const form = { values: { name: '', agentId: 'agent-a', selected: [], sourceMode: 'manual', sourceKind: 'database', enabled: true, configuration: { engine: 'file-system' } }, errors: {}, agents: { data: [] }, set: () => {}, setConfiguration: () => {}, job: undefined } as unknown as JobFormState

describe('file source hint', () => {
  it.each([['windowsVss'], ['linuxSnapshots']] as const)('mentions snapshot sources only while %s is on', (flag) => {
    const { unmount } = render(<SourceStep form={form} />)
    expect(screen.queryByText(/anlık görüntü kaynağı/)).not.toBeInTheDocument()
    unmount()
    setFeatureFlags({ [flag]: true })
    render(<SourceStep form={form} />)
    expect(screen.getByText(/anlık görüntü kaynağı/)).toBeInTheDocument()
  })

  it('uses plain words without SHA-256 manifest jargon and has no accessibility violations', async () => {
    const { container } = render(<SourceStep form={form} />)
    expect(screen.getByText(/Dosya izinleri ve bütünlük bilgisi yedekte korunur\. Yedekleme sırasında okunamayan veya değişen dosyalar atlanır ve nedenleriyle birlikte listelenir\./)).toBeInTheDocument()
    expect(screen.queryByText(/SHA-256 manifesti/)).not.toBeInTheDocument()
    const result = await axe.run(container, { rules: { 'color-contrast': { enabled: false }, region: { enabled: false } } })
    expect(result.violations).toEqual([])
  })
})

describe('manual database source', () => {
  const manual = (configuration: object) => {
    const setConfiguration = vi.fn()
    const state = { ...form, values: { ...form.values, configuration }, setConfiguration } as unknown as JobFormState
    render(<SourceStep form={state} />)
    return setConfiguration
  }

  it('lets SQL Server use SQL authentication', async () => {
    const setConfiguration = manual({ engine: 'mssql', integratedSecurity: true, encrypt: true })
    expect(screen.queryByLabelText('Veritabanı kullanıcı adı')).not.toBeInTheDocument()
    await userEvent.click(screen.getByRole('radio', { name: 'SQL Server oturumu (kullanıcı adı ve parola)' }))
    expect(setConfiguration).toHaveBeenCalledWith(expect.objectContaining({ integratedSecurity: false }))
  })

  it('shows the login fields once SQL authentication is chosen', () => {
    manual({ engine: 'mssql', integratedSecurity: false, encrypt: true })
    expect(screen.getByLabelText('Veritabanı kullanıcı adı')).toBeVisible()
  })

  it('lets PostgreSQL connect without TLS', async () => {
    const setConfiguration = manual({ engine: 'postgres', integratedSecurity: false, encrypt: true })
    await userEvent.click(screen.getByRole('checkbox', { name: 'Bağlantıyı şifrele' }))
    expect(setConfiguration).toHaveBeenCalledWith(expect.objectContaining({ encrypt: false }))
  })

  it('resets certificate trust when the host or port changes', () => {
    const setConfiguration = manual({ engine: 'mssql', integratedSecurity: true, encrypt: true, trustServerCertificate: true, host: 'sql01', port: 1433 })
    fireEvent.change(screen.getByLabelText(/^SQL Server ana/), { target: { value: 'sql02' } })
    expect(setConfiguration).toHaveBeenLastCalledWith(expect.objectContaining({ host: 'sql02', trustServerCertificate: false }))
    fireEvent.change(screen.getByRole('textbox', { name: 'Bağlantı noktası' }), { target: { value: '1434' } })
    expect(setConfiguration).toHaveBeenLastCalledWith(expect.objectContaining({ port: 1434, trustServerCertificate: false }))
  })

  it('offers certificate trust in the manual source, off by default and disabled without encryption', async () => {
    const setConfiguration = manual({ engine: 'mssql', integratedSecurity: true, encrypt: true, host: 'sql01', trustServerCertificate: false })
    const trust = screen.getByRole('checkbox', { name: 'Bu sunucunun sertifikasına yine de güven' })
    expect(trust).not.toBeChecked()
    expect(trust).toBeEnabled()
    await userEvent.click(trust)
    expect(setConfiguration).toHaveBeenLastCalledWith(expect.objectContaining({ trustServerCertificate: true }))
  })

  it('keeps malformed port text visible and reports an error at the field without NaN', async () => {
    const user = userEvent.setup()
    function Harness() {
      const [configuration, setConfiguration] = useState<BackupConfiguration>({ ...initialValues().configuration, engine: 'mssql', host: 'sql01', database: 'ERP', port: null })
      const [portDraft, setPortDraft] = useState<string | undefined>(undefined)
      const errors = validateStep('source', { ...form.values, name: 'n', agentId: 'agent-a', sourceMode: 'manual', configuration, portDraft } as JobFormState['values'])
      return <DatabaseSourceGroup configuration={configuration} errors={errors} portDraft={portDraft} onPortDraft={setPortDraft} onChange={next => { setConfiguration(next); setPortDraft(undefined) }} />
    }
    render(<Harness />)
    const input = screen.getByRole('textbox', { name: 'Bağlantı noktası' })
    await user.type(input, '1433e')
    expect(input).toHaveValue('1433e')
    expect(screen.getByText('Bağlantı noktası 1 ile 65535 arasında bir tam sayı olmalı.')).toBeInTheDocument()
    expect(screen.queryByText(/NaN/)).not.toBeInTheDocument()
    await user.clear(input)
    expect(screen.queryByText('Bağlantı noktası 1 ile 65535 arasında bir tam sayı olmalı.')).not.toBeInTheDocument()
  })
})

describe('automatic computer selection', () => {
  it('goes through chooseAgent so a trusted source does not carry over', () => {
    const chooseAgent = vi.fn()
    const state = { ...form, values: { ...form.values, sourceKind: 'database', sourceMode: 'discovery', agentId: '' }, agents: { data: [{ agentId: 'agent-a', operationalStatus: 'Online' }] }, chooseAgent } as unknown as JobFormState
    render(<SourceStep form={state} />)
    expect(chooseAgent).toHaveBeenCalledWith('agent-a')
  })
})

vi.mock('@/features/file-browsing/hooks', () => ({ useFileBrowse: vi.fn(() => ({ isPending: false, error: null, refetch: vi.fn(), data: { status: 'completed', entries: [] } })) }))

describe('file source without browse', () => {
  const fileForm = (agentStatus: string, capabilities: readonly { identifier: string; support: string }[]) => {
    const state = {
      ...form,
      values: { ...form.values, sourceKind: 'files', configuration: { engine: 'file-system' } },
      agents: { data: [{ agentId: 'agent-a', operationalStatus: agentStatus, capabilities }] },
    } as unknown as JobFormState
    return render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}><SourceStep form={state} /></QueryClientProvider>)
  }

  it('says plainly to bring an offline computer online', () => {
    fileForm('Offline', [])
    expect(screen.getByText(/bilgisayarı çevrimiçi yapın/)).toBeVisible()
    expect(screen.queryByRole('textbox', { name: /yol/ })).not.toBeInTheDocument()
  })

  it('says plainly to update an old backup program', () => {
    fileForm('Online', [])
    expect(screen.getByText(/Programı güncelleyin/)).toBeVisible()
    expect(screen.queryByRole('textbox', { name: /yol/ })).not.toBeInTheDocument()
  })
})
