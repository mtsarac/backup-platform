import { describe, expect, it } from 'vitest'
import { changeLanguage } from '@/lib/i18n/runtime'
import { hasNonStandardSettings, initialValues, switchEngine, type EngineMemory } from './job-form-values'
import { jobSteps, schedulePresetLabel, stepOfField, validateEdit, validateJob, validateStep } from './job-wizard-model'
import hostPortCases from './host-port-cases.json'
import type { BackupJob } from './types'
import { summaryRows } from './job-summary-rows'
import { render, screen } from '@/test/render'
import { createElement } from 'react'

describe('job steps', () => {
  it('has four steps in order', () => {
    expect(jobSteps).toEqual(['source', 'storage', 'schedule-protection', 'review'])
  })
  it.each([
    ['name', 'source'], ['agentId', 'source'], ['configuration.host', 'source'], ['configuration.databaseLogin.password', 'source'], ['configuration.files.paths[0]', 'source'],
    ['configuration.destinations[0].storageConnectionId', 'storage'], ['configuration.requiredVerifiedReplicaCount', 'storage'],
    ['schedule.cronExpression', 'schedule'], ['retryPolicy.maxAttempts', 'schedule'], ['retention.keepForSeconds', 'protection'], ['overlapPolicy', 'schedule'],
    ['configuration.encryptionPolicy', 'protection'], ['configuration.checksumPolicy', 'protection'], ['configuration.copyOnly', 'protection'],
  ] as const)('routes the server field %s to %s', (field, step) => {
    expect(stepOfField(field)).toBe(step)
  })
  it('does not claim a field it merely shares a prefix with, nor an unknown one', () => {
    expect(stepOfField('configuration.encrypt')).toBe('source')
    expect(stepOfField('configuration.encryptionPolicy')).toBe('protection')
    expect(stepOfField('configuration.unknown')).toBeUndefined()
  })
  it('a new job encrypts by default', () => {
    expect(initialValues().configuration.encryptionPolicy).toBe('Required')
  })
})

describe('step validation', () => {
  const values = { ...initialValues(), sourceMode: 'manual' as const, sourceKind: 'database' as const }
  it('asks for name and computer on the first step only', () => {
    expect(Object.keys(validateStep('source', values))).toEqual(expect.arrayContaining(['name', 'agentId', 'configuration.host', 'configuration.database']))
    expect(validateStep('storage', values)).toEqual({})
    expect(validateStep('protection', values)).toEqual({})
  })
  it('starts a new job on every day at 02:00', () => {
    expect(initialValues().plan[0]!.schedule.cronExpression).toBe('0 2 * * *')
  })
  it('names a standard schedule from its type instead of calling it custom', () => {
    expect(schedulePresetLabel('0 2 * * *')).toBe('Her gün 02:00')
    expect(schedulePresetLabel('30 14 * * 1,3,5')).toBe('Seçili günler 14:30')
    expect(schedulePresetLabel('0 2,8,14,20 * * *')).toBe('Her 6 saat')
    expect(schedulePresetLabel('0 5,17 * * *')).toBeUndefined()
  })

  it('reads English daily times the same way as preset times', () => {
    changeLanguage('en')
    try {
      expect(schedulePresetLabel('0 2 * * *')).toBe('Every day at 02:00')
      expect(schedulePresetLabel('48 15 * * *')).toBe('Every day at 15:48')
      expect(schedulePresetLabel('30 14 * * 1,3,5')).toBe('Selected days at 14:30')
    } finally { changeLanguage('tr') }
  })
  it('blocks selected days with no day chosen, in the wizard and in the detail form', () => {
    const empty = { ...values, plan: [{ ...values.plan[0]!, draft: { kind: 'days' as const, days: [], time: '02:00' } }] }
    expect(validateStep('schedule', empty).scheduleDays).toBeTruthy()
    expect(validateEdit('schedule', empty).scheduleDays).toBeTruthy()
  })
  it('asks a new job to pick a discovered source or go manual before anything else of the source', () => {
    const discovery = { ...initialValues(), sourceKind: 'database' as const }
    expect(Object.keys(validateStep('source', discovery))).toEqual(['name', 'agentId', 'source'])
    expect(validateStep('source', { ...discovery, name: 'n', selected: ['ERP'] })['source']!).toBeUndefined()
  })
  it('reports the first invalid step of a whole job', () => {
    expect(validateJob(values).firstInvalid).toBe('source')
    const valid = { ...values, name: 'n', agentId: 'a', configuration: { ...values.configuration, host: 'h', database: 'd' } }
    expect(validateJob(valid)).toEqual({ errors: {}, firstInvalid: undefined })
    expect(validateJob({ ...valid, retry: { ...valid.retry, maxAttempts: 0 } }).firstInvalid).toBe('schedule')
  })
  it('requires a whole replica count within the available destination and 3-2-1 bounds', () => {
    const destination = values.configuration.destinations[0]!
    const configuration = { ...values.configuration, destinations: [destination, { ...destination, isPrimary: false }, { ...destination, isPrimary: false }], enforceThreeTwoOne: true }
    for (const count of [0, 2, 2.5, 4, NaN]) {
      expect(validateStep('storage', { ...values, configuration: { ...configuration, requiredVerifiedReplicaCount: count } })['configuration.requiredVerifiedReplicaCount']!).toBeTruthy()
    }
    expect(validateStep('storage', { ...values, configuration: { ...configuration, requiredVerifiedReplicaCount: 3 } })).toEqual({})
  })
})

describe('engine switching', () => {
  it('gives back what was typed for an engine when returning to it', () => {
    const start = { ...initialValues().configuration, host: 'sql', database: 'ERP', port: 1450, integratedSecurity: false, copyOnly: false, checksumPolicy: 'Disabled' as const }
    const toPg = switchEngine(start, {} as EngineMemory, 'postgres')
    expect(toPg.configuration).toMatchObject({ engine: 'postgres', host: '', database: '', port: 5432, checksumPolicy: 'Preferred' })
    const back = switchEngine({ ...toPg.configuration, host: 'pg' }, toPg.memory, 'mssql')
    expect(back.configuration).toMatchObject({ engine: 'mssql', host: 'sql', database: 'ERP', port: 1450, integratedSecurity: false, copyOnly: false, checksumPolicy: 'Disabled' })
    expect(switchEngine(back.configuration, back.memory, 'postgres').configuration.host).toBe('pg')
  })
  it('resets encryption and certificate trust when the engine changes', () => {
    const start = { ...initialValues().configuration, compressionPolicy: 'Disabled' as const, encryptionPolicy: 'Required' as const, storagePrefix: 'x', encrypt: false, trustServerCertificate: true }
    expect(switchEngine(start, {}, 'file-system').configuration).toMatchObject({ compressionPolicy: 'Disabled', encryptionPolicy: 'Required', storagePrefix: 'x', encrypt: true, trustServerCertificate: false, host: 'localhost' })
  })
})

describe('editing an existing job', () => {
  const values = { ...initialValues(), sourceKind: 'database' as const }
  it('checks only what a section form shows, so hidden saved values never block a save', () => {
    expect(validateEdit('schedule', { ...values, retry: { ...values.retry, maxAttempts: 0 } })).toEqual({})
    expect(validateEdit('protection', values)).toEqual({})
    const files = { ...values.configuration, engine: 'file-system' as const, database: 'src', files: { paths: [], includes: [], excludes: [], symlinkPolicy: 'Skip' as const } }
    expect(Object.keys(validateEdit('source', { ...values, sourceMode: 'manual' as const, name: 'n', configuration: files }))).toEqual(['configuration.files.paths'])
  })
  it('validates the editable source fields of an existing database job', () => {
    const blank = { ...values, sourceMode: 'manual' as const, name: 'n', agentId: '', configuration: { ...values.configuration, host: ' ', database: '', port: 70000, integratedSecurity: false, databaseLogin: null, databaseCredentialReference: null } }
    expect(Object.keys(validateEdit('source', blank)).sort()).toEqual(['configuration.database', 'configuration.databaseLogin.password', 'configuration.databaseLogin.userName', 'configuration.host', 'configuration.port'])
    const named = { ...blank, configuration: { ...blank.configuration, host: 'sql02', database: 'ERP2', port: 1433, databaseLogin: { userName: 'sa', password: 'secret' } } }
    expect(validateEdit('source', named)).toEqual({})
    const kept = { ...named, configuration: { ...named.configuration, databaseLogin: null, databaseCredentialReference: 'cred-1' } }
    expect(validateEdit('source', kept)).toEqual({})
  })
  it.each([
    ['sql01,14330', 'Bağlantı noktasını sunucu adına değil, Bağlantı noktası alanına yazın.'],
    ['db.local:1433', 'Bağlantı noktasını sunucu adına değil, Bağlantı noktası alanına yazın.'],
    ['sql 01', 'Sunucu adında yalnızca İngilizce harf, rakam, nokta, tire, alt çizgi, ters eğik çizgi ve iki nokta olabilir.'],
  ])('rejects the server name %s at its own field', (host, message) => {
    const configuration = { ...values.configuration, host, database: 'ERP' }
    expect(validateEdit('source', { ...values, sourceMode: 'manual' as const, name: 'n', configuration })).toEqual({ 'configuration.host': message })
  })
  it.each(['sql01', 'sql01\\SQLEXPRESS', '::1', 'fe80::1', 'db_1.local'])('accepts the server name %s', host => {
    const configuration = { ...values.configuration, host, database: 'ERP' }
    expect(validateEdit('source', { ...values, sourceMode: 'manual' as const, name: 'n', configuration })).toEqual({})
  })
  it('accepts a PostgreSQL server name with its port when the Port field is empty', () => {
    const configuration = { ...values.configuration, engine: 'postgres' as const, host: 'db.local:5433', port: null, database: 'ERP', databaseCredentialReference: 'cred-1', integratedSecurity: false }
    expect(validateEdit('source', { ...values, sourceMode: 'manual' as const, name: 'n', agentId: 'agent-a', configuration })).toEqual({})
  })

  it.each(hostPortCases)('applies the shared host and port rule to $engine $host with port $port', ({ engine, host, port, field }) => {
    const configuration = { ...values.configuration, engine: engine as 'mssql' | 'postgres', database: 'ERP', host, port, integratedSecurity: engine === 'mssql', databaseCredentialReference: engine === 'postgres' ? 'cred-1' : null }
    const errors = validateEdit('source', { ...values, sourceMode: 'manual' as const, name: 'n', agentId: 'agent-a', configuration })
    expect(Object.keys(errors)).toEqual(field ? [field] : [])
  })

  it('gives one PostgreSQL-specific error at the server name when it contains a backslash', () => {
    const configuration = { ...values.configuration, engine: 'postgres' as const, database: 'ERP', host: 'db.local\\inst', port: 5432, integratedSecurity: false, databaseCredentialReference: 'cred-1' }
    const errors = validateEdit('source', { ...values, sourceMode: 'manual' as const, name: 'n', agentId: 'agent-a', configuration })
    expect(Object.keys(errors)).toEqual(['configuration.host'])
    expect(errors['configuration.host']).not.toContain('ters eğik çizgi')
  })
  it('validates the editable file source reference of an existing file job', () => {
    const files = { ...values.configuration, engine: 'file-system' as const, database: 'bad ref!', files: { paths: ['a'], includes: ['**'], excludes: [], symlinkPolicy: 'Skip' as const } }
    expect(Object.keys(validateEdit('source', { ...values, sourceMode: 'manual' as const, name: 'n', configuration: files }))).toEqual(['configuration.database'])
    expect(validateEdit('source', { ...values, sourceMode: 'manual' as const, name: 'n', configuration: { ...files, database: 'customerfiles' } })).toEqual({})
  })
  it('asks for at least one folder or file when no file path is selected, and keeps the technical text for invalid paths', () => {
    const files = { ...values.configuration, engine: 'file-system' as const, database: 'src', files: { paths: [] as string[], includes: ['**'], excludes: [] as string[], symlinkPolicy: 'Skip' as const } }
    const source = { ...values, sourceMode: 'manual' as const, name: 'n', configuration: files }
    expect(validateEdit('source', source)['configuration.files.paths']).toBe('Yedeklenecek en az bir klasör veya dosya seçin.')
    const invalid = { ...files, files: { ...files.files, paths: ['/abs/path'] } }
    expect(validateEdit('source', { ...source, configuration: invalid })['configuration.files.paths']).toBe('1–256 geçerli göreli yol girin.')
  })
  const standard = { ...initialValues().configuration, host: 'h', database: 'd' }
  const job = { name: 'n', agentId: 'a', configuration: standard, retryPolicy: initialValues().retry, overlapPolicy: 'Skip', plan: { entries: [{ backupType: 'Full' as const, schedule: initialValues().plan[0]!.schedule }] }, retention: initialValues().retention } as BackupJob
  it.each([
    ['a standard job', {}, false],
    ['a retry count', { retryPolicy: { ...job.retryPolicy, maxAttempts: 9 } }, true],
    ['a queueing overlap policy', { overlapPolicy: 'Queue' }, true],
    ['a missed-run tolerance', { plan: { entries: [{ backupType: 'Full' as const, schedule: { ...job.plan!.entries[0]!.schedule, missedRunGraceSeconds: 5 } }] } }, true],
    ['a delete grace period', { retention: { ...job.retention!, deleteGracePeriodSeconds: 5 } }, true],
    ['a storage prefix', { configuration: { ...standard, storagePrefix: 'x' } }, true],
    ['a checksum policy', { configuration: { ...standard, checksumPolicy: 'Disabled' } }, true],
    ['a copy-only flag other than the engine default', { configuration: { ...standard, copyOnly: false } }, true],
    ['the PostgreSQL defaults', { configuration: { ...standard, engine: 'postgres', copyOnly: false, checksumPolicy: 'Preferred' } }, false],
    ['file filters', { configuration: { ...standard, engine: 'file-system', files: { paths: ['.'], includes: ['**'], excludes: ['*.tmp'], symlinkPolicy: 'Skip' } } }, true],
    ['a standard chain plan', { configuration: { ...standard, copyOnly: false }, plan: { entries: [
      job.plan!.entries[0]!,
      { backupType: 'Differential' as const, schedule: { ...job.plan!.entries[0]!.schedule, missedRunGraceSeconds: 1800 } },
      { backupType: 'TransactionLog' as const, schedule: { ...job.plan!.entries[0]!.schedule, missedRunGraceSeconds: 1800 } },
    ] } }, false],
    ['a typed missed-run tolerance', { plan: { entries: [
      job.plan!.entries[0]!,
      { backupType: 'TransactionLog' as const, schedule: { ...job.plan!.entries[0]!.schedule, missedRunGraceSeconds: 60 } },
    ] } }, true],
  ])('reports %s as non-standard: %s', (_name, patch, expected) => {
    expect(hasNonStandardSettings({ ...job, ...patch } as BackupJob)).toBe(expected)
  })
})

describe('job summary source row', () => {
  it('names a whole-root file selection instead of a bare dot', () => {
    const values = initialValues()
    const configuration = { ...values.configuration, engine: 'file-system' as const, database: 'documents', files: { paths: ['.'], includes: ['**'], excludes: [] as string[], symlinkPolicy: 'Skip' as const } }
    const row = summaryRows({ values: { ...values, configuration }, agentLabel: 'a', connections: [] }).find(item => item.label === 'Kaynak')!
    render(createElement('div', null, row.value))
    expect(screen.getByText(/Klasörün tamamı/)).toBeInTheDocument()
    expect(screen.queryByText(/^\.$/)).not.toBeInTheDocument()
  })

  it('shows the port with the server', () => {
    const values = initialValues()
    const configuration = { ...values.configuration, host: 'sql01', port: 1433, database: 'ERP' }
    const row = summaryRows({ values: { ...values, configuration }, agentLabel: 'a', connections: [] }).find(item => item.label === 'Kaynak')!
    render(createElement('div', null, row.value))
    expect(screen.getByText(/sql01:1433/)).toBeInTheDocument()
  })

  it.each([
    ['fe80::1', 1433, '([fe80::1]:1433)'],
    ['', 5432, '(-)'],
    ['db.local:5433', 5432, '(db.local:5433)'],
  ])('formats host %s with port %s as %s', (host, port, expected) => {
    const values = initialValues()
    const configuration = { ...values.configuration, host, port, database: 'ERP' }
    const row = summaryRows({ values: { ...values, configuration }, agentLabel: 'a', connections: [] }).find(item => item.label === 'Kaynak')!
    render(createElement('div', null, row.value))
    expect(screen.getByText(new RegExp(expected.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')))).toBeInTheDocument()
  })
})

describe('job summary schedule', () => {
  it('names the backup types in the chosen language', () => {
    const values = initialValues()
    const full = values.plan[0]!
    const plan = (['Full', 'Differential', 'TransactionLog'] as const).map(backupType => ({ ...full, backupType }))
    const text = () => String(summaryRows({ values: { ...values, plan }, agentLabel: '', connections: [] }).find(row => row.step === 'schedule')!.value)
    expect(text()).toMatch(/^Tam yedek: .* · Fark yedeği: .* · İşlem günlüğü yedeği: /)
  })
})
