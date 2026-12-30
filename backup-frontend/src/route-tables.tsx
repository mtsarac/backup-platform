import { Navigate, Route } from 'react-router-dom'
import { NotFound } from './components/layout/not-found'
import {
  DashboardPage,
  ClientsPage,
  ClientDetailPage,
  AgentRegisterPage,
  BackupCenterLayout,
  BackupJobsPage,
  BackupJobDetailPage,
  BackupJobWizardPage,
  BackupsPage,
  BackupDetailPage,
  FirstBackupPage,
  DiscoveryPage,
  InstanceDetailPage,
  UploadBandwidthPage,
  StorageLayout,
  ConnectionList,
  ConnectionDetail,
  ConnectionWizard,
  RestoresPage,
  RestoreDetailPage,
  RestoreWizardPage,
  ChainRestorePage,
  SharesPage,
  PlatformDashboardPage,
  PlatformPlansPage,
  PlatformStoragePage,
  PlatformStorageAreasPage,
  PlatformStorageConnectionsPage,
  PlatformStorageLayout,
  PlatformQuotaPoliciesPage,
  PlatformTenantsPage,
  PlatformTenantDetailPage,
  PlatformUsersPage,
  PlatformAgentsPage,
  PlatformAgentDetailPage,
  PlatformAuditPage,
  NotificationsPage,
  NotificationAdministration, PlatformNotificationTransportsPage,
  PlatformAgentSettingsPage,
  PlatformRecoveryFilePage,
  EncryptionPage,
  SettingsLayout,
  ProfileSettingsPage,
  SecuritySettingsPage,
  SessionsSettingsPage,
  PersonalNotificationsPage,
  GeneralSettingsPage,
  MembersSettingsPage,
  RetentionSettingsPage,
  DeliveriesPage,
  PlatformDemoRequestsPage,
  PlatformSharesPage,
  PlatformSettingsLayout,
} from './lazy-route-pages'


export const tenantRoutes = <>
  <Route index element={<DashboardPage />} />
  <Route path="agents" element={<ClientsPage />} />
  <Route path="agents/databases" element={<DiscoveryPage />} />
  <Route path="agents/:id" element={<ClientDetailPage />} />
  <Route path="enrollment" element={<AgentRegisterPage />} />
  <Route path="first-backup" element={<FirstBackupPage />} />
  <Route element={<BackupCenterLayout />}>
    <Route path="backup-jobs" element={<BackupJobsPage />} />
    <Route path="backup-runs" element={<BackupsPage />} />
    <Route path="backup-runs/:id" element={<BackupDetailPage />} />
    <Route path="restores" element={<RestoresPage />} />
    <Route path="backup-shares" element={<SharesPage />} />
  </Route>
  <Route path="backup-jobs/new" element={<BackupJobWizardPage />} />
  <Route path="backup-jobs/:id" element={<BackupJobDetailPage />} />
  <Route path="backup-jobs/:id/restore" element={<ChainRestorePage />} />
  <Route path="backup-runs/:id/restore" element={<RestoreWizardPage />} />
  <Route path="storage" element={<StorageLayout />}>
    <Route index element={<ConnectionList />} />
  </Route>
  <Route path="storage/connections/new" element={<ConnectionWizard />} />
  <Route path="storage/connections/:connectionId" element={<ConnectionDetail />} />
  <Route path="discovery/instances/:instanceId" element={<InstanceDetailPage />} />
  <Route path="restores/:id" element={<RestoreDetailPage />} />
  <Route path="settings" element={<SettingsLayout />}>
    <Route index element={<Navigate to="profile" replace />} />
    <Route path="profile" element={<ProfileSettingsPage />} />
    <Route path="security" element={<SecuritySettingsPage />} />
    <Route path="sessions" element={<SessionsSettingsPage />} />
    <Route path="personal-notifications" element={<PersonalNotificationsPage />} />
    <Route path="general" element={<GeneralSettingsPage />} />
    <Route path="members" element={<MembersSettingsPage />} />
    <Route path="notifications" element={<NotificationsPage />} />
    <Route path="deliveries" element={<DeliveriesPage />} />
    <Route path="recovery-key" element={<EncryptionPage />} />
    <Route path="bandwidth" element={<UploadBandwidthPage />} />
    <Route path="retention" element={<RetentionSettingsPage />} />
  </Route>
  <Route path="*" element={<NotFound />} />
</>

export const platformRoutes = <>
  <Route index element={<PlatformDashboardPage />} />
  <Route path="tenants" element={<PlatformTenantsPage />} />
  <Route path="tenants/:tenantId" element={<PlatformTenantDetailPage />} />
  <Route path="tenants/:tenantId/agents/:agentId" element={<PlatformAgentDetailPage />} />
  <Route path="plans" element={<PlatformPlansPage />} />
  <Route path="storage" element={<PlatformStorageLayout />}>
    <Route index element={<PlatformStoragePage />} />
    <Route path="areas" element={<PlatformStorageAreasPage />} />
    <Route path="connections" element={<PlatformStorageConnectionsPage />} />
  </Route>
  <Route path="quota-policies" element={<PlatformQuotaPoliciesPage />} />
  <Route path="users" element={<PlatformUsersPage />} />
  <Route path="agents" element={<PlatformAgentsPage />} />
  <Route path="audit" element={<PlatformAuditPage />} />
  <Route path="shares" element={<PlatformSharesPage />} />
  <Route path="demo-requests" element={<PlatformDemoRequestsPage />} />
  <Route path="settings" element={<Navigate to="/platform/notification-transports" replace />} />
  <Route element={<PlatformSettingsLayout />}>
    <Route path="notification-transports" element={<PlatformNotificationTransportsPage />} />
    <Route path="failed-deliveries" element={<NotificationAdministration />} />
    <Route path="agent-settings" element={<PlatformAgentSettingsPage />} />
    <Route path="recovery-file" element={<PlatformRecoveryFilePage />} />
  </Route>
  <Route path="*" element={<NotFound />} />
</>
