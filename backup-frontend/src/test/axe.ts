import axe from 'axe-core'

/** Axe violations of a rendered tree as `rule: selectors`; color contrast needs real layout and landmarks need the full shell, so both are skipped. */
export async function axeViolations(container: HTMLElement) {
  const result = await axe.run(container, { rules: { 'color-contrast': { enabled: false }, region: { enabled: false } } })
  return result.violations.map((v) => `${v.id}: ${v.nodes.map((n) => n.target.join(' ')).join(', ')}`)
}
