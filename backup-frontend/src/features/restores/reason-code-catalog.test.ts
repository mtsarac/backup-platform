/// <reference types="node" />
import { readdirSync, readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { afterEach, describe, expect, it } from 'vitest'
import { changeLanguage } from '@/lib/i18n/runtime'
import { failureMessage } from '@/lib/api/failure-messages'
import { chainReasonText } from './chain-reason-messages'

const read = (file: string) => readFileSync(resolve(import.meta.dirname, '../../../../backup-backend/src', file), 'utf8')

const sources = [
  ['providers/backup/abstractions/Database/RestoreModels.cs', 'RestoreReasonCodes'],
  ['providers/backup/mssql/Restore/SqlServerRestoreFailureClassifier.cs', 'SqlServerRestoreReasons'],
  ['providers/backup/mssql/Backup/SqlServerBackupFailureClassifier.cs', 'SqlServerBackupReasons'],
  ['providers/backup/mssql/PreChecks/SqlServerFullBackupPreCheck.cs', 'SqlServerPreCheckReasons'],
  ['providers/backup/postgresql/PostgreSqlReasons.cs', 'PostgreSqlReasons'],
  ['agent/core/Restore/RestoreFailureMapping.cs', 'RestorePipelineReasons'],
  ['core/domain/Restores/RestorePlanPrecheck.cs', 'RestorePlanReasons'],
  ['core/domain/Restores/RestorePointResolver.cs', 'RestorePointResolver'],
] as const

function declarations(file: string, className: string) {
  const body = read(file).split(new RegExp(`class ${className}\\b`))[1]!.split('\n}')[0]!
  return [...body.matchAll(/const string (\w+) =\s*(?:"([^"]*)"|(\w+)\.(\w+))/g)]
    .filter(([, name]) => className !== 'RestorePointResolver' || name!.endsWith('Reason'))
    .filter(([, name]) => !name!.endsWith('Message'))
    .map(([, name, value, fromClass, fromName]) => ({ className, name: name!, value, fromClass, fromName }))
}

const all = sources.flatMap(([file, className]) => declarations(file, className))
const valueOf = (item: (typeof all)[number]): string =>
  item.value ?? valueOf(all.find((other) => other.className === item.fromClass && other.name === item.fromName)!)

const chainClasses = ['RestorePlanReasons', 'RestorePointResolver']
const providerFiles = (dir: string): string[] => readdirSync(resolve(import.meta.dirname, '../../../../backup-backend/src', dir), { withFileTypes: true, recursive: true })
  .filter((entry) => entry.isFile() && entry.name.endsWith('.cs') && /Restore/.test(resolve(entry.parentPath, entry.name).split('/providers/')[1]!))
  .map((entry) => resolve(entry.parentPath, entry.name))
const failedChecks = providerFiles('providers/backup').flatMap((file) =>
  [...readFileSync(file, 'utf8').matchAll(/\bFailed\(\s*[\w.]+,\s*(\w+)\.(\w+)/g)].map(([, className, name]) => all.find((item) => item.className === className && item.name === name)))
  .filter((item): item is (typeof all)[number] => item !== undefined)
const rejections = read('core/domain/Restores/RestoreFailureCodes.cs').split('enum RestoreSourceRejection')[1]!.split('}')[0]!
  .match(/\b[A-Z]\w+/g)!.map((name) => name.replace(/(?<!^)([A-Z])/g, '_$1').toLowerCase())

const codes = [...new Set([
  ...failedChecks.map(valueOf),
  ...all.filter((item) => chainClasses.includes(item.className)).map(valueOf),
  ...rejections,
  'replica-unavailable',
])]

const text = (code: string) => {
  return chainReasonText(code) ?? failureMessage(code, 'restore')
}
const fallback = () => failureMessage('not-a-code', 'restore')

describe('restore reason code catalog', () => {
  afterEach(() => changeLanguage('tr'))

  it.each(codes)('%s has a Turkish and an English text', async (code) => {
    const turkish = text(code)
    expect(turkish).not.toBe(fallback())

    await changeLanguage('en')

    expect(text(code)).not.toBe(turkish)
    expect(text(code)).not.toBe(fallback())
  })
})
