import { tx, useLanguage } from '@/lib/i18n'
import { createBrowserRouter, Navigate, Route, RouterProvider, Routes } from 'react-router-dom'
import { ProtectedRoute } from './components/auth/protected-route'
import { PlatformAdminRoute } from './components/auth/platform-admin-route'
import { AppShell } from './components/layout/app-shell'
import { AccountShell } from './components/layout/account-shell'
import { AccountLayout } from './pages/account/account-layout'
import { AccountPage } from './pages/account/account-page'
import { PlatformShell } from './components/layout/platform-shell'
import { QueryState } from './components/data/query-state'
import { useAuth } from './features/auth/use-auth'
import { TenantProvider } from './features/tenancy/tenant-provider'
import { ProductPage } from './pages/product/product-page'
import { LoginPage } from './pages/login/login-page'
import { TenantLandingPage } from './pages/tenancy/tenant-landing-page'
import { ForgotPasswordPage } from './pages/login/forgot-password-page'
import { ResetPasswordPage } from './pages/login/reset-password-page'
import { VerifyEmailPage } from './pages/login/verify-email-page'
import { SessionsPage } from './pages/login/sessions-page'
import { SecurityPage } from './pages/login/security-page'
import { PasskeysPage } from './pages/login/passkeys-page'
import { Button } from './components/ui/button'
import { RouteError } from './components/layout/route-error'
import { platformRoutes, tenantRoutes } from './route-tables'

export function AppRoutes() {
  useLanguage()
  const { isAuthenticated, isLoading, error, refresh } = useAuth()
  if (isLoading) return <div className="mx-auto max-w-lg p-6"><QueryState isPending error={null} /></div>
  if (error) return <div className="mx-auto max-w-lg space-y-4 p-6"><QueryState isPending={false} error={error} /><Button onClick={refresh}>{tx("Tekrar dene")}</Button></div>
  return <Routes>
    <Route path="/login" element={<LoginPage />} />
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
      {['sessions', 'security', 'passkeys'].map((page) => <Route key={page} path={`/${page}`} element={<Navigate to={`/account/${page}`} replace />} />)}
      <Route path="/tenants/:tenantId/*" element={<TenantProvider><AppShell><Routes>{tenantRoutes}</Routes></AppShell></TenantProvider>} />
      <Route path="/platform" element={<PlatformAdminRoute />}>
        <Route element={<PlatformShell />}>{platformRoutes}</Route>
      </Route>
      <Route path="*" element={<Navigate to="/" replace />} />
    </Route>
  </Routes>
}
const router = createBrowserRouter([{ path: '*', element: <AppRoutes />, errorElement: <RouteError /> }])

export default function App() {
  useLanguage()
  return <RouterProvider router={router} /> }
