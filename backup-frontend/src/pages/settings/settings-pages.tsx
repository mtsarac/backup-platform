import { Link } from 'react-router-dom'
import { AccessDenied } from '@/components/auth/access-denied'
import { QueryState } from '@/components/data/query-state'
import { buttonVariants } from '@/components/ui/button-variants'
import { Card } from '@/components/ui/card'
import { Fact, Facts, Section } from '@/components/ui/section'
import { AccountPage } from '@/pages/account/account-page'
import { PasskeysPage } from '@/pages/login/passkeys-page'
import { SecurityPage } from '@/pages/login/security-page'
import { SessionsPage } from '@/pages/login/sessions-page'
import { useAuth } from '@/features/auth/use-auth'
import { useNotificationPolicy } from '@/features/notifications/hooks'
import { MembershipsSection } from '@/features/platform/tenant-members'
import { RetentionSection } from '@/features/shares/retention-section'
import { useTenant } from '@/features/tenancy/use-tenant'
import { platformOnlyMessage } from '@/lib/api/failure-messages'
import { tx, useLanguage } from '@/lib/i18n'

export function ProfileSettingsPage() {
  useLanguage()
  return <AccountPage embedded />
}

export function SecuritySettingsPage() {
  useLanguage()
  return <div className="space-y-6">
    <SecurityPage embedded />
    <Card padding="lg"><SessionsPage embedded /></Card>
    <Card padding="lg"><PasskeysPage embedded /></Card>
  </div>
}

export function PersonalNotificationsPage() {
  useLanguage()
  const { tenantId } = useTenant()
  const policy = useNotificationPolicy()
  return <Card padding="lg">
    <Section title={tx('Bildirim tercihlerim')} description={tx('Bildirimler çalışma alanına gönderilir; hangi olayların bildirileceğini çalışma alanı bildirimi belirler.')}>
      <QueryState isPending={policy.isPending} error={policy.error}>
        {policy.data && <div className="space-y-4">
          <Facts columns={2}>
            <Fact label={tx('Çalışma alanı bildirimleri')}>{policy.data.enabled ? tx('Açık') : tx('Kapalı')}</Fact>
            <Fact label={tx('Düzelme bildirimleri')}>{policy.data.recoveryNotifications ? tx('Açık') : tx('Kapalı')}</Fact>
          </Facts>
          <p className="text-sm text-muted-foreground">{tx('Güvenlik bildirimleri her zaman gösterilir. Bildirim ayarlarını değiştirmek için çalışma alanı bildirimlerine gidin.')}</p>
          <Link className={buttonVariants({ variant: 'outline' })} to={`/tenants/${tenantId}/settings/notifications`}>{tx('Çalışma alanı bildirimleri')}</Link>
        </div>}
      </QueryState>
    </Section>
  </Card>
}

export function GeneralSettingsPage() {
  useLanguage()
  const { tenant } = useTenant()
  return <Card padding="lg">
    <Section title={tx('Genel')} description={tx('Bu çalışma alanının temel bilgileri.')}>
      <Facts columns={1}>
        <Fact label={tx('Çalışma alanı adı')}>{tenant.name}</Fact>
      </Facts>
    </Section>
  </Card>
}

export function MembersSettingsPage() {
  useLanguage()
  const { tenantId, tenant } = useTenant()
  return <MembershipsSection tenantId={tenantId} tenantName={tenant.name} scope="tenant" />
}

export function RetentionSettingsPage() {
  useLanguage()
  const { user } = useAuth()
  if (user?.role !== 'PlatformAdmin') return <AccessDenied what={platformOnlyMessage()} />
  return <RetentionSection />
}
