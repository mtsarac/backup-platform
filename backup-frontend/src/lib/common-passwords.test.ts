/// <reference types="node" />
import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { describe, expect, it } from 'vitest'
import { isCommonPassword } from './common-passwords'

describe('common passwords', () => {
  it('covers every entry of the backend list', () => {
    const list = readFileSync(resolve(import.meta.dirname, '../../../backup-backend/src/modules/identity/common-passwords.txt'), 'utf8')
    const entries = list.split(/\r?\n/).map(line => line.trim()).filter(Boolean)
    expect(entries.length).toBeGreaterThan(9000)
    expect(entries.filter(entry => !isCommonPassword(entry))).toEqual([])
  })

  it('rejects representative breached passwords outside the old sample', () => {
    for (const value of ['trustno1', 'qwerty123', 'abc12345', 'passw0rd', '1q2w3e4r', 'zaq12wsx']) expect(isCommonPassword(value)).toBe(true)
  })
})
