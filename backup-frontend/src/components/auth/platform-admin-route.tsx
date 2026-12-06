import { Outlet } from 'react-router-dom'
import { AccessDenied } from '@/components/auth/access-denied'
import { platformOnlyMessage } from '@/lib/api/failure-messages'
import { useAuth } from '@/features/auth/use-auth'

export function PlatformAdminRoute() {
  const { user } = useAuth()
  if (user?.role !== 'PlatformAdmin') return <AccessDenied standalone what={platformOnlyMessage()} />
  return <Outlet />
}
