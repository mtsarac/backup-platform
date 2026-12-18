import { createHash } from 'node:crypto'
import { readFileSync } from 'node:fs'
import path from 'node:path'

export const ICON_VERSION_PLACEHOLDER = '%ICON_VERSION%'
export const ICON_FILES = ['favicon.ico', 'favicon.svg'] as const

export function iconVersion(publicDir: string): string {
  const hash = createHash('sha256')
  for (const file of ICON_FILES) {
    hash.update(readFileSync(path.join(publicDir, file)))
  }
  return hash.digest('hex').slice(0, 12)
}

export function versionIconLinks(html: string, version: string): string {
  return html.replaceAll(ICON_VERSION_PLACEHOLDER, version)
}
