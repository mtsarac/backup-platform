import { fireEvent, screen } from '@testing-library/react'
import { render } from '@/test/render'
import userEvent from '@testing-library/user-event'
import { fieldKit } from '@/features/backup-jobs/job-field-kit'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { setFeatureFlags } from '@/features/feature-flags/feature-flags'
import type { JobFormState } from '@/features/backup-jobs/use-job-form'
import { SourceStep } from './source-step'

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

  it('resets certificate trust when the host or port changes and offers the choice there', () => {
    const setConfiguration = manual({ engine: 'mssql', integratedSecurity: true, encrypt: true, trustServerCertificate: true, host: 'sql01', port: 1433 })
    expect(screen.getByRole('checkbox', { name: 'Bu sunucunun sertifikasına yine de güven' })).toBeChecked()
    fireEvent.change(screen.getByLabelText(/^SQL Server ana/), { target: { value: 'sql02' } })
    expect(setConfiguration).toHaveBeenLastCalledWith(expect.objectContaining({ host: 'sql02', trustServerCertificate: false }))
    fireEvent.change(screen.getByRole('spinbutton', { name: 'Bağlantı noktası' }), { target: { value: '1434' } })
    expect(setConfiguration).toHaveBeenLastCalledWith(expect.objectContaining({ port: 1434, trustServerCertificate: false }))
  })

  it('surfaces malformed numeric port text as NaN for field validation', () => {
    const onChange = vi.fn()
    const { container } = render(<>{fieldKit({}).number('configuration.port', 'Bağlantı noktası', 1433, onChange)}</>)
    const input = container.querySelector('input')!
    Object.defineProperty(input, 'validity', { value: { badInput: true } })
    fireEvent.change(input, { target: { value: '' } })
    expect(onChange).toHaveBeenCalledWith(Number.NaN)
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
