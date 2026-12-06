import { tx } from '@/lib/i18n'

export function accountRoleLabel(role: string): string {
  return role === 'PlatformAdmin' ? tx('Platform yöneticisi') : role === 'UserAdmin' ? tx('Kullanıcı') : role
}
