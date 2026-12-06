export function DetailList({ items }: { items: readonly { label: string; value: string }[] }) {
  return <dl className="space-y-0.5 text-xs">{items.map(item => <div key={item.label}><dt className="inline text-muted-foreground">{item.label}: </dt><dd className="inline break-all">{item.value}</dd></div>)}</dl>
}
