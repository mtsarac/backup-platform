import type { BackupArtifact } from './types'

export interface PathSegment {
  label: string
  path: string
}

export function hasCentralBackupReplica(artifact: Pick<BackupArtifact, 'replicas'>): boolean {
  return artifact.replicas.some(replica => replica.storageProvider.toLowerCase() === 'central')
}

export function pathSegments(path: string): PathSegment[] {
  if (!path) return []
  const parts = path.split('/').filter(Boolean)
  const segments: PathSegment[] = []
  let current = ''
  for (const part of parts) {
    current = current ? `${current}/${part}` : part
    segments.push({ label: part, path: current })
  }
  return segments
}

export function isCoveredBySelectedAncestor(path: string, selected: ReadonlySet<string>): boolean {
  const parts = path.split('/')
  let prefix = ''
  for (let index = 0; index < parts.length - 1; index += 1) {
    prefix = prefix ? `${prefix}/${parts[index]}` : parts[index]!
    if (selected.has(prefix)) return true
  }
  return false
}

export function selectedTotalSizeBytes(selectedPaths: readonly string[], sizeByPath: Readonly<Record<string, number>>): number | null {
  const selectedSet = new Set(selectedPaths)
  let total = 0
  let counted = 0
  for (const path of selectedPaths) {
    if (isCoveredBySelectedAncestor(path, selectedSet)) continue
    const size = sizeByPath[path]
    if (typeof size !== 'number' || !Number.isFinite(size)) return null
    total += size
    counted += 1
  }
  return counted > 0 ? total : 0
}
