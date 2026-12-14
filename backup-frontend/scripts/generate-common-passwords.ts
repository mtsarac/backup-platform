import { readFileSync, writeFileSync } from 'node:fs'
import { dirname, resolve } from 'node:path'
import { fileURLToPath } from 'node:url'

const here = dirname(fileURLToPath(import.meta.url))

const source = resolve(here, '../../backup-backend/src/modules/identity/common-passwords.txt')
const target = resolve(here, '../src/lib/common-passwords.ts')
const entries = readFileSync(source, 'utf8').split(/\r?\n/).map(line => line.trim()).filter(Boolean)
const unique = [...new Set(entries.map(entry => entry.toLowerCase()))]
const body = unique.map(entry => `  ${JSON.stringify(entry)},`).join('\n')
writeFileSync(target, `const COMMON_PASSWORDS = new Set([\n${body}\n])\n\nexport function isCommonPassword(value: string) {\n  return COMMON_PASSWORDS.has(value.trim().toLowerCase())\n}\n`)
