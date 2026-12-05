import type { StatusBadgeVariant } from '@/components/ui/status-badge'
import type { StatusLevel } from '@/lib/status'

export const levelVariant: Record<StatusLevel, StatusBadgeVariant> = { safe: 'success', attention: 'warning', urgent: 'error', running: 'running', pending: 'pending', info: 'neutral', neutral: 'neutral' }
