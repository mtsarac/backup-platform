import { readFileSync, readdirSync } from 'node:fs'
import { join, relative, resolve, sep } from 'node:path'
import { parse } from '@babel/parser'
import { describe, expect, it } from 'vitest'

const frontendRoot = resolve(import.meta.dirname, '../..')
const sourceRoot = resolve(frontendRoot, 'src')
const changingMethods = new Set(['POST', 'PUT', 'PATCH', 'DELETE'])
const mutationWrappers: Record<string, number> = { useChannelMutation: 0, useDeletionMutation: 0, useTransportMutation: 0, useCleanupMutation: 1 }

const directCallExceptions: Record<string, Record<string, string>> = {
  prepareDownload: { 'src/features/shares/share-download.tsx': 'the download control is hidden below 1024 px', 'src/features/artifacts/artifact-download.tsx': 'the download control is hidden below 1024 px' },
  listBackupFiles: { 'src/features/artifacts/backup-file-browser.tsx': 'read-only folder listing sent via POST to keep paths out of URLs and logs; allowed on phone (#1248)' },
  prepareSelectionDownload: { 'src/features/artifacts/backup-file-browser.tsx': 'single-file download from a file backup is allowed on phone (#1248); multi-select is hidden below 1024 px' },
  createEnrollmentToken: { 'src/features/first-backup/computer-step.tsx': 'the first backup page is hidden below 1024 px', 'src/features/agents/add-agent-dialog.tsx': 'the dialog checks isLargeScreen before the call' },
  revokeEnrollmentToken: { 'src/features/agents/add-agent-dialog.tsx': 'the dialog checks isLargeScreen before the call' },
  createFileBrowse: { 'src/features/file-browsing/hooks.ts': 'runs inside the file browse mutation' },
  cancelUserDeletion: { 'src/pages/platform/platform-users-page.tsx': 'the row menu is hidden below 1024 px' },
  enableUser: { 'src/pages/platform/platform-users-page.tsx': 'the row menu is hidden below 1024 px' },
  saveBackupJob: { 'src/features/backup-jobs/save-section.ts': 'runs inside the save job mutation' },
  changeBackupPlan: { 'src/features/backup-jobs/save-section.ts': 'runs inside the save job mutation' },
  changeBackupRetention: { 'src/features/backup-jobs/save-section.ts': 'runs inside the save job mutation' },
  storeDatabaseLogin: { 'src/features/restores/stored-login-panel.tsx': 'the restore wizard is hidden below 1024 px' },
  issueRecoveryFile: { 'src/features/platform/recovery-file/recovery-file-form.tsx': 'direct call keeps the password, file and code out of the mutation cache' },
  startPlatformSetup: { 'src/pages/setup/setup-page.tsx': 'public first-run screen; direct call keeps the password, file and code out of the mutation cache' },
  finishPlatformSetup: { 'src/pages/setup/setup-page.tsx': 'public first-run screen; direct call keeps the password, file and code out of the mutation cache' },
}

type AstNode = { type: string; start: number; end: number; loc?: { start: { line: number } } | null } & Record<string, unknown>

function asNode(value: unknown): AstNode | undefined {
  return value && typeof value === 'object' && typeof (value as { type?: unknown }).type === 'string' ? value as AstNode : undefined
}

function parseSource(file: string): AstNode {
  const parsed: unknown = parse(readFileSync(file, 'utf8'), { sourceType: 'module', plugins: file.endsWith('.tsx') ? ['typescript', 'jsx'] : ['typescript'] })
  return asNode(parsed)!
}

function children(node: AstNode): AstNode[] {
  const result: AstNode[] = []
  for (const [key, value] of Object.entries(node)) {
    if (key === 'loc' || key === 'start' || key === 'end' || key.endsWith('Comments')) continue
    for (const item of Array.isArray(value) ? value : [value]) {
      const child = asNode(item)
      if (child) result.push(child)
    }
  }
  return result
}

function descendants(node: AstNode): AstNode[] {
  return children(node).flatMap(child => [child, ...descendants(child)])
}

function keyName(node: AstNode): string | undefined {
  const key = asNode(node.key)
  if (!key) return undefined
  if (key.type === 'Identifier') return String(key.name)
  if (key.type === 'StringLiteral') return String(key.value)
  return undefined
}

function changesData(node: AstNode): boolean {
  return descendants(node).some(child => {
    const method = asNode(child.value)
    return child.type === 'ObjectProperty' && keyName(child) === 'method' && method?.type === 'StringLiteral' && changingMethods.has(String(method.value))
  })
}

function exportedChangingFunctions(source: AstNode): string[] {
  const names: string[] = []
  const program = asNode(source.program)
  if (!program) return names
  for (const statement of children(program)) {
    if (statement.type !== 'ExportNamedDeclaration') continue
    const declaration = asNode(statement.declaration)
    if (!declaration) continue
    const id = asNode(declaration.id)
    if (declaration.type === 'FunctionDeclaration' && id && changesData(declaration)) names.push(String(id.name))
    if (declaration.type === 'VariableDeclaration' && Array.isArray(declaration.declarations)) {
      for (const item of declaration.declarations) {
        const declarator = asNode(item)
        const declaratorId = declarator ? asNode(declarator.id) : undefined
        if (declarator && declaratorId?.type === 'Identifier' && changesData(declarator)) names.push(String(declaratorId.name))
      }
    }
  }
  return names
}

type DirectCall = { name: string; line: number; ancestors: AstNode[] }

function directCalls(source: AstNode, changing: ReadonlySet<string>): DirectCall[] {
  const hits: DirectCall[] = []
  const visit = (node: AstNode, ancestors: AstNode[]) => {
    const callee = asNode(node.callee)
    if (node.type === 'CallExpression' && callee?.type === 'Identifier' && changing.has(String(callee.name))) {
      hits.push({ name: String(callee.name), line: node.loc?.start.line ?? 0, ancestors })
    }
    for (const child of children(node)) visit(child, [...ancestors, node])
  }
  visit(source, [])
  return hits
}

function insideMutationFn(call: DirectCall): boolean {
  for (const ancestor of call.ancestors) {
    if (ancestor.type === 'ObjectProperty' && keyName(ancestor) === 'mutationFn') return true
    if (ancestor.type !== 'CallExpression') continue
    const callee = asNode(ancestor.callee)
    const wrapper = callee?.type === 'Identifier' ? String(callee.name) : ''
    if (!(wrapper in mutationWrappers) || !Array.isArray(ancestor.arguments)) continue
    const argument = asNode(ancestor.arguments[mutationWrappers[wrapper]!])
    if (argument && call.ancestors.includes(argument)) return true
  }
  return false
}

function sourceFiles(directory: string): string[] {
  return readdirSync(directory, { withFileTypes: true }).flatMap(entry => {
    const path = join(directory, entry.name)
    if (entry.isDirectory()) return sourceFiles(path)
    return /\.(ts|tsx)$/.test(entry.name) && !/\.test\.(ts|tsx)$/.test(entry.name) ? [path] : []
  })
}

describe('desktop-only coverage of changing calls', () => {
  it('keeps every changing api call inside a mutation or a named exception', () => {
    const files = sourceFiles(sourceRoot)
    const changing = new Set(files.filter(file => /(^|\/)api\.ts$/.test(file)).flatMap(file => exportedChangingFunctions(parseSource(file))))
    expect(changing.size).toBeGreaterThan(20)
    const unaccounted = files
      .filter(file => !/(^|\/)api\.ts$/.test(file))
      .flatMap(file => {
        const path = relative(frontendRoot, file).split(sep).join('/')
        return directCalls(parseSource(file), changing)
          .filter(call => !insideMutationFn(call))
          .filter(call => !(path in (directCallExceptions[call.name] ?? {})))
          .map(call => `${call.name} at ${path}:${call.line}`)
      })
    expect(unaccounted).toEqual([])
  })
})
