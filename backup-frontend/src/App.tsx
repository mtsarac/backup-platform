import { lazy, Suspense } from 'react'
import { useQuery } from '@tanstack/react-query'
import { tx, useLanguage } from '@/lib/i18n'
import { createBrowserRouter, Navigate, Route, RouterProvider, Routes } from 'react-router-dom'
import { ProtectedRoute } from './components/auth/protected-route'
import { PlatformAdminRoute } from './components/auth/platform-admin-route'
import { QueryState } from './components/data/query-state'
import { useAuth } from './features/auth/use-auth'
import { TenantProvider } from './features/tenancy/tenant-provider'
import { ProductPage } from './pages/product/product-page'
import { PrivacyPage } from './pages/privacy/privacy-page'
import { LoginPage } from './pages/login/login-page'
import { Button } from './components/ui/button'
import { NotFound } from './components/layout/not-found'
import { RouteError } from './components/layout/route-error'
import { platformRoutes, tenantRoutes } from './route-tables'
import { getSetupStatus, setupStatusKey } from './features/setup/api'

const AppShell = lazy(() => import('./components/layout/app-shell').then((m) => ({ default: m.AppShell })))
const AccountShell = lazy(() => import('./components/layout/account-shell').then((m) => ({ default: m.AccountShell })))
const AccountLayout = lazy(() => import('./pages/account/account-layout').then((m) => ({ default: m.AccountLayout })))
const AccountPage = lazy(() => import('./pages/account/account-page').then((m) => ({ default: m.AccountPage })))
const PlatformShell = lazy(() => import('./components/layout/platform-shell').then((m) => ({ default: m.PlatformShell })))
const TenantLandingPage = lazy(() => import('./pages/tenancy/tenant-landing-page').then((m) => ({ default: m.TenantLandingPage })))
const ForgotPasswordPage = lazy(() => import('./pages/login/forgot-password-page').then((m) => ({ default: m.ForgotPasswordPage })))
const ResetPasswordPage = lazy(() => import('./pages/login/reset-password-page').then((m) => ({ default: m.ResetPasswordPage })))
const VerifyEmailPage = lazy(() => import('./pages/login/verify-email-page').then((m) => ({ default: m.VerifyEmailPage })))
const SessionsPage = lazy(() => import('./pages/login/sessions-page').then((m) => ({ default: m.SessionsPage })))
const SecurityPage = lazy(() => import('./pages/login/security-page').then((m) => ({ default: m.SecurityPage })))
const PasskeysPage = lazy(() => import('./pages/login/passkeys-page').then((m) => ({ default: m.PasskeysPage })))
const SetupPage = lazy(() => import('./pages/setup/setup-page').then((m) => ({ default: m.SetupPage })))

export function AppRoutes() {
  useLanguage()
  const { isAuthenticated, isLoading, error, refresh } = useAuth()
  const setup = useQuery({ queryKey: setupStatusKey, queryFn: ({ signal }) => getSetupStatus(signal), retry: false, enabled: !isLoading && !error && !isAuthenticated })
  if (isLoading) return <div className="mx-auto max-w-lg p-6"><QueryState isPending error={null} /></div>
  if (error) return <div className="mx-auto max-w-lg space-y-4 p-6"><QueryState isPending={false} error={error} /><Button onClick={refresh}>{tx("Tekrar dene")}</Button></div>
  if (!isAuthenticated && setup.isPending) return <div className="mx-auto max-w-lg p-6"><QueryState isPending error={null} /></div>
  if (!isAuthenticated && setup.error) return <div className="mx-auto max-w-lg space-y-4 p-6"><QueryState isPending={false} error={setup.error} /><Button onClick={() => void setup.refetch()}>{tx("Tekrar dene")}</Button></div>
  if (!isAuthenticated && setup.data?.required) return <Suspense fallback={<div className="mx-auto max-w-lg p-6"><QueryState isPending error={null} /></div>}><Routes>
    <Route path="/setup" element={<SetupPage />} />
    <Route path="*" element={<Navigate to="/setup" replace />} />
  </Routes></Suspense>
  return <Suspense fallback={<div className="mx-auto max-w-lg p-6"><QueryState isPending error={null} /></div>}><Routes>
    <Route path="/setup" element={<Navigate to="/login" replace />} />
    <Route path="/login" element={<LoginPage />} />
    <Route path="/privacy" element={<PrivacyPage />} />
    <Route path="/forgot-password" element={<ForgotPasswordPage />} />
    <Route path="/reset-password" element={<ResetPasswordPage />} />
    <Route path="/verify-email" element={<VerifyEmailPage />} />
    <Route path="/" element={isAuthenticated ? <TenantLandingPage /> : <ProductPage />} />
    <Route element={<ProtectedRoute isAuthenticated={isAuthenticated} />}>
      <Route path="/account" element={<AccountShell />}>
        <Route element={<AccountLayout />}>
          <Route index element={<AccountPage />} />
          <Route path="sessions" element={<SessionsPage />} />
          <Route path="security" element={<SecurityPage />} />
          <Route path="passkeys" element={<PasskeysPage />} />
        </Route>
      </Route>
      <Route path="/tenants/:tenantId/*" element={<TenantProvider><AppShell><Routes>{tenantRoutes}</Routes></AppShell></TenantProvider>} />
      <Route path="/platform" element={<PlatformAdminRoute />}>
        <Route element={<PlatformShell />}>{platformRoutes}</Route>
      </Route>
    </Route>
    <Route path="*" element={<NotFound standalone />} />
  </Routes></Suspense>
}
const router = createBrowserRouter([{ path: '*', element: <AppRoutes />, errorElement: <RouteError /> }])

export default function App() {
  useLanguage()
  return <RouterProvider router={router} /> }
