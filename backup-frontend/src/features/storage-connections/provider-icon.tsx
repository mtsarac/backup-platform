import { Cloud, Database, HardDrive, Server } from 'lucide-react'

const icons = { local: HardDrive, central: Cloud, sftp: Server, ftp: Server, 'google-drive': Cloud } as const

export function ProviderIcon({ providerType }: { providerType: string }) {
  const Icon = Object.hasOwn(icons, providerType) ? icons[providerType as keyof typeof icons] : Database
  return <span aria-hidden="true" className="mt-0.5 shrink-0 text-muted-foreground"><Icon className="size-5" /></span>
}
