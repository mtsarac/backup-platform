import type { RestorePointResolution } from '@/features/restores/types'
import type { BackupArtifact } from './types'

export function artifactRestoreEndAt(artifact: BackupArtifact, resolution: RestorePointResolution | undefined): string | null {
  for (const path of resolution?.paths ?? []) {
    const point = path.points.find((item) => item.artifactId === artifact.id)
    if (point) return point.at
    const member = path.members.find((item) => item.artifactId === artifact.id)
    if (member) return member.lastValidRestoreTime ?? member.at
  }
  return null
}
