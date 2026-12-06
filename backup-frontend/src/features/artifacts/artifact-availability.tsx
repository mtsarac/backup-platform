import { useLanguage } from '@/lib/i18n'
import { StatusBadge } from '@/components/ui/status-badge'
import { artifactAvailability } from './availability'
import { levelVariant } from './level-variant'
import type { BackupArtifact } from './types'

export function ArtifactAvailability({ artifact }: { artifact: BackupArtifact }) {
  useLanguage()
  const { level, label, reason } = artifactAvailability(artifact)
  return <span className="block max-w-64 space-y-0.5"><StatusBadge variant={levelVariant[level]}>{label}</StatusBadge>{reason && <span className="block break-words text-xs text-muted-foreground">{reason}</span>}</span>
}
