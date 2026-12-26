import { tx } from '@/lib/i18n'
import type { BackupConfiguration } from '@/features/backup-jobs/types'
import { loginErrors } from '@/features/backup-jobs/database-login-validation'
import { validFilePaths } from './file-path-validation'
import { isChainPlan, type JobValues } from './job-form-values'
import { formatSeconds } from '@/lib/format'
import { readSchedule } from './schedule-model'

export const jobSteps = ['source', 'storage', 'schedule-protection', 'review'] as const
export type JobStep = (typeof jobSteps)[number]
export type EditSection = 'source' | 'storage' | 'schedule' | 'protection'
export const editSections: readonly EditSection[] = ['source', 'storage', 'schedule', 'protection']
export const wizardStepOf = (section: EditSection): JobStep => section === 'schedule' || section === 'protection' ? 'schedule-protection' : section

export function stepLabel(step: JobStep | EditSection) {
  switch (step) {
    case 'schedule-protection': return tx('Zamanlama ve Koruma')
    case 'source': return tx('Kaynak')
    case 'storage': return tx('Depolama')
    case 'schedule': return tx('Zamanlama')
    case 'protection': return tx('Koruma')
    case 'review': return tx('Özet ve onay')
  }
}

export const schedulePresets = [['Her gün 02:00', '0 2 * * *'], ['Her gün 08:00', '0 8 * * *'], ['Günde 2 kez (08:00 ve 20:00)', '0 8,20 * * *']] as const
const day = 86400
export const retentionPresets = [7, 14, 30, 90].map(days => [days * day, days] as const)

export function schedulePresetLabel(cronExpression: string) {
  const label = schedulePresets.find(([, cron]) => cron === cronExpression)?.[0]
  if (label) return tx(label)
  const model = readSchedule(cronExpression)
  if (model.kind === 'daily') return tx('Her gün {0}', { '0': model.time })
  if (model.kind === 'days') return tx('Seçili günler {0}', { '0': model.time })
  if (model.kind === 'hourly') return model.intervalHours === 1 ? tx('Her saat') : tx('Her {0} saat', { '0': model.intervalHours })
  if (model.kind === 'minutes') return tx('Her {0} dakika', { '0': model.intervalMinutes })
  return undefined
}

export function keepForLabel(seconds: number) {
  return seconds > 0 && seconds % day === 0 ? tx('{0} gün', { '0': seconds / day }) : formatSeconds(seconds)
}

const configurationKeys: Record<EditSection, readonly (keyof BackupConfiguration)[]> = {
  source: ['engine', 'host', 'database', 'port', 'integratedSecurity', 'databaseCredentialReference', 'databaseLogin', 'files', 'encrypt', 'trustServerCertificate'],
  storage: ['destinations', 'requiredVerifiedReplicaCount', 'enforceThreeTwoOne', 'sourceSite', 'storagePrefix', 'stagingReference'],
  schedule: [],
  protection: ['copyOnly', 'checksumPolicy', 'compressionPolicy', 'encryptionPolicy'],
}
const requestFields: Record<EditSection, readonly string[]> = {
  source: ['name', 'enabled', 'agentId'],
  storage: [],
  schedule: ['plan', 'cronExpression', 'timeZone', 'missedRunGraceSeconds', 'overlapPolicy', 'retryPolicy'],
  protection: ['retention'],
}
const owners = Object.fromEntries(editSections.map(step => [step, [...requestFields[step], ...configurationKeys[step].map(key => `configuration.${key}`)]])) as Record<EditSection, string[]>

function owns(prefix: string, name: string) {
  return name === prefix || name === prefix.split('.').at(-1) || name.startsWith(`${prefix}.`) || name.startsWith(`${prefix}[`)
}
export function stepOfField(field: string): EditSection | undefined {
  const name = field.replace(/^schedule\./, '').replace(/^(Full|Differential|TransactionLog)\./, '')
  return editSections.find(step => owners[step].some(prefix => owns(prefix, name)))
}

export function validateEdit(section: EditSection, values: JobValues): StepErrors {
  if (section === 'protection') return {}
  const errors = validateStep(section, values)
  if (section === 'schedule') return { ...(errors.scheduleDays ? { scheduleDays: errors.scheduleDays } : {}), ...(errors.plan ? { plan: errors.plan } : {}) }
  return section === 'storage' ? errors : Object.fromEntries(Object.entries(errors).filter(([key]) => key !== 'agentId' && key !== 'source'))
}

export type StepErrors = Record<string, string>
export function validateStep(step: JobStep | EditSection, values: JobValues): StepErrors {
  if (step === 'schedule-protection') return { ...validateStep('schedule', values), ...validateStep('protection', values) }
  const errors: StepErrors = {}
  if (step === 'source') {
    if (!values.sourceKind) { errors.sourceKind = tx('Yedeklenecek türü seçin.'); return errors }
    if (!values.name.trim()) errors.name = tx('İş adını girin.')
    if (!values.agentId) errors.agentId = tx('Bir yedekleme bilgisayarı seçin.')
    if (values.sourceMode === 'discovery' && !values.selected.length) { errors.source = tx('Otomatik keşiften bir veritabanı seçin veya kaynağı elle yapılandırın.'); return errors }
    const { host, database, port } = values.configuration
    if (values.configuration.engine === 'file-system') {
      if (!/^[A-Za-z0-9_.-]{1,128}$/.test(database)) errors['configuration.database'] = tx('Geçerli bir dosya kaynağı referansı girin.')
      const files = values.configuration.files
      if (!files || !validFilePaths(files.paths)) errors['configuration.files.paths'] = files && files.paths.length === 0 ? tx('Yedeklenecek en az bir klasör veya dosya seçin.') : tx('1–256 geçerli göreli yol girin.')
      if (files && !validFilePaths(files.includes, false, false)) errors['configuration.files.includes'] = tx('En fazla 256 geçerli göreli filtre girin.')
      if (files && !validFilePaths(files.excludes, false, false)) errors['configuration.files.excludes'] = tx('En fazla 256 geçerli göreli filtre girin.')
      return errors
    }
    const isPg = values.configuration.engine === 'postgres'
    const singleColon = (value: string) => {
      const colon = value.indexOf(':')
      return colon >= 0 && colon === value.lastIndexOf(':')
    }
    const validEmbeddedPort = (value: string) => {
      const colon = value.indexOf(':')
      const name = value.slice(0, colon)
      const digits = value.slice(colon + 1)
      if (!name || !/^\d+$/.test(digits)) return false
      const embedded = Number(digits)
      return Number.isInteger(embedded) && embedded >= 1 && embedded <= 65535
    }
    if (!host.trim()) errors['configuration.host'] = tx('Database sunucusunun host adını girin.')
    else if (host.includes(',')) errors['configuration.host'] = tx('Bağlantı noktasını sunucu adına değil, Bağlantı noktası alanına yazın.')
    else if (isPg ? !/^[A-Za-z0-9._:-]{1,253}$/.test(host) : !/^[A-Za-z0-9._\\:-]{1,253}$/.test(host)) errors['configuration.host'] = tx(isPg ? 'PostgreSQL sunucu adında yalnızca İngilizce harf, rakam, nokta, tire, alt çizgi ve iki nokta olabilir.' : 'Sunucu adında yalnızca İngilizce harf, rakam, nokta, tire, alt çizgi, ters eğik çizgi ve iki nokta olabilir.')
    else if (singleColon(host) && (isPg ? port !== null || !validEmbeddedPort(host) : true)) errors['configuration.host'] = tx('Bağlantı noktasını sunucu adına değil, Bağlantı noktası alanına yazın.')
    if (!database.trim()) errors['configuration.database'] = tx('Database adını girin.')
    if (isPg && new TextEncoder().encode(database).length > 63) errors['configuration.database'] = tx('PostgreSQL Database adı en fazla 63 UTF-8 byte olabilir.')
    if (!values.configuration.integratedSecurity) {
      const login = loginErrors(values.configuration.databaseLogin, Boolean(values.configuration.databaseCredentialReference))
      if (login?.userName) errors['configuration.databaseLogin.userName'] = login.userName
      if (login?.password) errors['configuration.databaseLogin.password'] = login.password
    }
    if (values.portDraft !== undefined && values.portDraft !== '' && !/^\d+$/.test(values.portDraft)) errors['configuration.port'] = tx('Port 1 ile 65535 arasında bir tam sayı olmalı.')
    else if (port !== null && !(Number.isInteger(port) && port >= 1 && port <= 65535)) errors['configuration.port'] = tx('Port 1 ile 65535 arasında bir tam sayı olmalı.')
    else if (!isPg && host.includes('\\') && port !== null) errors['configuration.port'] = tx('Instance adı içeren host ile port birlikte verilemez; birini seçin.')
  } else if (step === 'storage') {
    const { requiredVerifiedReplicaCount: count, destinations, enforceThreeTwoOne } = values.configuration
    const minimum = enforceThreeTwoOne ? 3 : 1
    if (!Number.isInteger(count) || count < minimum || count > destinations.length) {
      errors['configuration.requiredVerifiedReplicaCount'] = tx('{0} ile {1} arasında bir tam sayı girin.', { '0': minimum, '1': destinations.length })
    }
  } else if (step === 'schedule') {
    const { plan, retry } = values
    if (!plan.some(entry => entry.backupType === 'Full')) errors.plan = tx('Planda bir tam yedek olmalı.')
    if (isChainPlan(plan) && !plan.find(entry => entry.backupType === 'Full')?.schedule.enabled) errors.plan = tx('Tam yedek zamanlaması zincir için zorunlu.')
    if (values.configuration.copyOnly && isChainPlan(plan)) errors.copyOnly = tx('Fark veya işlem günlüğü yedeği için copy-only kapatılmalı.')
    for (const entry of plan) {
      const prefix = entry.backupType === 'Full' ? '' : `${entry.backupType}.`
      const model = entry.draft ?? readSchedule(entry.schedule.cronExpression)
      if (entry.schedule.enabled && model.kind === 'days' && model.days.length === 0) errors[`${prefix}scheduleDays`] = tx('En az bir gün seçin.')
      if (entry.schedule.enabled && !entry.schedule.cronExpression.trim()) errors[`${prefix}cronExpression`] = tx('Cron ifadesini girin veya hazır bir zamanlama seçin.')
      if (entry.schedule.enabled && (!Number.isFinite(entry.schedule.missedRunGraceSeconds) || entry.schedule.missedRunGraceSeconds < 60 || entry.schedule.missedRunGraceSeconds > 604800)) errors[`${prefix}missedRunGraceSeconds`] = tx('Gecikme payı 1 dakika ile 7 gün arasında olmalı.')
    }
    if (!Number.isInteger(retry.maxAttempts) || retry.maxAttempts < 1) errors['retryPolicy.maxAttempts'] = tx('Toplam deneme sayısı en az 1 olan bir tam sayı olmalı.')
    if (!Number.isFinite(retry.initialDelaySeconds) || retry.initialDelaySeconds < 0) errors['retryPolicy.initialDelaySeconds'] = tx('Gecikme sıfır veya daha büyük olmalı.')
    if (!Number.isFinite(retry.maxDelaySeconds) || retry.maxDelaySeconds < retry.initialDelaySeconds) errors['retryPolicy.maxDelaySeconds'] = tx('En uzun gecikme ilk gecikmeden küçük olamaz.')
    if (!Number.isFinite(retry.jitter) || retry.jitter < 0 || retry.jitter > 1) errors['retryPolicy.jitter'] = tx('Rastgele gecikme oranı 0 ile 1 arasında olmalı.')
  }
  return errors
}

export function validateJob(values: JobValues) {
  const byStep = editSections.map(step => [step, validateStep(step, values)] as const)
  return { errors: Object.assign({}, ...byStep.map(([, errors]) => errors)) as StepErrors, firstInvalid: byStep.find(([, errors]) => Object.keys(errors).length > 0)?.[0] }
}
