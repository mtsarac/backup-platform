import type { ReactNode } from 'react'
import { NotFound } from '@/components/layout/not-found'
import { isFeatureEnabled, type FeatureKey } from './feature-flags'

export function FeatureGate({ feature, children }: { feature: FeatureKey; children: ReactNode }) {
  return isFeatureEnabled(feature) ? children : <NotFound />
}
