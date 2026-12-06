import { tx, useLanguage } from '@/lib/i18n'
import { capabilityLabels } from './format'
import type { AgentCapability } from './types'
import { StatusPill } from '@/components/data/status-pill'

const supportOrder: Record<string, number> = { Supported: 0, Unknown: 1, Unsupported: 2 }
const groups = [
  { support: 'Supported', get title() { return tx("Desteklenenler") } },
  { support: 'Unknown', get title() { return tx("Durumu bilinmeyenler") } },
  { support: 'Unsupported', get title() { return tx("Desteklenmeyenler") } },
] as const

function sortCapabilities(capabilities: AgentCapability[]) {
  return [...capabilities].sort((a, b) => (supportOrder[a.support] ?? 1) - (supportOrder[b.support] ?? 1) || a.identifier.localeCompare(b.identifier))
}

/** Full list grouped by support state; unknown support values land with the unknown ones. */
export function CapabilityList({ capabilities }: { capabilities: AgentCapability[] }) {
  useLanguage()
  const known = new Set<string>(groups.map((group) => group.support))
  return <div className="space-y-5 text-body text-foreground">
    {groups.map((group) => {
      const items = sortCapabilities(capabilities.filter((item) => group.support === 'Unknown' ? item.support === 'Unknown' || !known.has(item.support) : item.support === group.support))
      if (items.length === 0) return null
      return <div key={group.support} className="space-y-2">
        <h3 className="text-sm font-semibold text-muted-foreground">{group.title} ({items.length})</h3>
        <ul className="divide-y divide-border rounded-lg border border-border">
          {items.map((capability) => <li key={capability.identifier} className="flex flex-wrap items-center gap-x-3 gap-y-1 px-4 py-2.5">
            <span className="min-w-0 break-words font-medium">{capabilityLabels[capability.identifier] ?? capability.identifier}</span>
            <StatusPill domain="capability" status={capability.support} />
            {capabilityLabels[capability.identifier] && <code className="break-all text-xs text-muted-foreground">{capability.identifier}</code>}
            {capability.version && <span className="text-xs text-muted-foreground">{capability.version}</span>}
          </li>)}
        </ul>
      </div>
    })}
  </div>
}
