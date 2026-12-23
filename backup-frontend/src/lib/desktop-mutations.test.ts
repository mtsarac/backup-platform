import { readFileSync, readdirSync } from 'node:fs'
import { join, relative, resolve, sep } from 'node:path'
import { describe, expect, it } from 'vitest'

const frontendRoot = resolve(import.meta.dirname, '../..')
const sourceRoot = resolve(frontendRoot, 'src')
const mutating = /method:\s*['"](POST|PUT|PATCH|DELETE)['"]/

const directMutationExceptions: Record<string, string> = {
  'src/features/auth/auth-provider.tsx': 'sign-in, sign-out and session refresh are allowed in DESIGN.md',
  'src/features/artifacts/direct-download.ts': 'starting a download is blocked by hiding the control; a plain file link is allowed',
  'src/pages/account/account-page.tsx': 'account deletion is blocked by the page and the dialog',
  'src/pages/login/email-verification-card.tsx': 'email verification is allowed in DESIGN.md',
  'src/pages/login/forgot-password-page.tsx': 'password reset is allowed in DESIGN.md',
  'src/pages/login/login-page.tsx': 'sign-in and second factor are allowed in DESIGN.md',
  'src/pages/login/passkeys-page.tsx': 'passkey changes are blocked by the page',
  'src/pages/login/reset-password-page.tsx': 'password reset is allowed in DESIGN.md',
  'src/pages/login/security-page.tsx': 'password change is allowed; two-factor changes are blocked by the page',
  'src/pages/login/sessions-page.tsx': 'ending sessions is allowed in DESIGN.md',
  'src/pages/login/verify-email-page.tsx': 'email verification is allowed in DESIGN.md',
  'src/pages/product/product-page.tsx': 'the public demo request is not a signed-in mutation',
}

function sourceFiles(directory: string): string[] {
  return readdirSync(directory, { withFileTypes: true }).flatMap(entry => {
    const path = join(directory, entry.name)
    if (entry.isDirectory()) return sourceFiles(path)
    return /\.(ts|tsx)$/.test(entry.name) && !/\.test\.(ts|tsx)$/.test(entry.name) ? [path] : []
  })
}

describe('desktop-only coverage of changing calls', () => {
  it('keeps every changing call inside a mutation, an api module or a named exception', () => {
    const unaccounted = sourceFiles(sourceRoot)
      .filter(file => mutating.test(readFileSync(file, 'utf8')))
      .map(file => relative(frontendRoot, file).split(sep).join('/'))
      .filter(file => !file.endsWith('/api.ts'))
      .filter(file => !readFileSync(resolve(frontendRoot, file), 'utf8').includes('useMutation'))
      .filter(file => !(file in directMutationExceptions))
    expect(unaccounted).toEqual([])
  })
})
