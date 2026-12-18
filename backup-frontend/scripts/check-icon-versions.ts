import { readFileSync } from 'node:fs'
import path from 'node:path'
import { ICON_FILES, iconVersion } from './icon-version.ts'

const root = path.resolve(import.meta.dirname, '..')
const html = readFileSync(path.join(root, 'dist/index.html'), 'utf8')
const version = iconVersion(path.join(root, 'public'))
const missing = ICON_FILES.filter((file) => !html.includes(`/${file}?v=${version}`))

if (missing.length > 0) {
  console.error(`dist/index.html is missing a versioned icon link for: ${missing.join(', ')}`)
  process.exit(1)
}
