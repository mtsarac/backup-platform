import { spawnSync } from 'node:child_process'

export default function globalSetup() {
  const container = process.env.E2E_POSTGRES_CONTAINER
  if (container) {
    spawnSync('docker', ['exec', container, 'psql', '-U', 'postgres', '-d', 'backup_platform_dev', '-c', 'DELETE FROM login_throttle_entries'], { stdio: 'ignore' })
  }
}
