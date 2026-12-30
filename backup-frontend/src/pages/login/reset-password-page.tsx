import { useState } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { AuthLayout } from '@/components/layout/auth-layout'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import { Field } from '@/components/ui/field'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { PasswordInput } from '@/components/ui/password-input'
import { PasswordField } from '@/components/ui/password-field'
import { usePageTitle } from '@/hooks/use-page-title'
import { apiRequest, ApiError } from '@/lib/api/client'
import { type ErrorDescription, describeError } from '@/lib/api/failure-messages'
import { tx, useLanguage } from '@/lib/i18n'

export function ResetPasswordPage() {
  useLanguage()
  usePageTitle(tx('Şifre sıfırlama'))
  const token = useSearchParams()[0].get('token') ?? ''
  const [password, setPassword] = useState('')
  const [confirmation, setConfirmation] = useState('')
  const [done, setDone] = useState(false)
  const [loading, setLoading] = useState(false)
  const [error, setError] = useState<ErrorDescription | null>(null)
  const [fieldErrors, setFieldErrors] = useState<{ next?: string; confirm?: string }>({})

  const fail = (what: string, action: string) => setError({ what, action, technical: [] })

  const submit = async (event: React.FormEvent) => {
    event.preventDefault()
    setError(null)
    setFieldErrors({})
    if (password !== confirmation) { setFieldErrors({ confirm: tx('Yeni şifreler eşleşmiyor.') }); return }
    setLoading(true)
    try {
      await apiRequest('auth/password-reset/complete', { method: 'POST', json: { token, newPassword: password } })
      setDone(true)
    } catch (err) {
      const code = err instanceof ApiError && err.status === 400 ? err.code : undefined
      if (code === 'invalid_token') fail(tx('Sıfırlama bağlantısı geçersiz veya süresi dolmuş.'), tx('Yeni bir sıfırlama bağlantısı isteyin.'))
      else if (code === 'password_common_or_breached' || code === 'password_too_short' || code === 'password_too_long' || code === 'password_required') setFieldErrors({ next: describeError(err).what })
      else setError(describeError(err))
    } finally {
      setLoading(false)
    }
  }

  return (
    <AuthLayout title={tx('Şifre sıfırlama')}>
          {done ? (
            <Notice tone="success">{tx('Şifreniz güncellendi. Tüm oturumlarınız sonlandırıldı; yeni şifrenizle giriş yapın.')}</Notice>
          ) : !token ? (
            <Notice tone="warning">{tx('Sıfırlama bağlantısı geçersiz veya süresi dolmuş.')}</Notice>
          ) : (
            <Card as="form" padding="lg" onSubmit={submit} className="space-y-4">
              <PasswordField label={tx('Yeni şifre')} required showRules error={fieldErrors.next} value={password} onChange={(value) => { setPassword(value); setFieldErrors((errors) => ({ ...errors, next: undefined })) }} />
              <Field label={tx('Yeni şifre (tekrar)')} required error={fieldErrors.confirm}>
                {(control) => <PasswordInput {...control} autoComplete="new-password" value={confirmation} onChange={(event) => setConfirmation(event.target.value)} required />}
              </Field>
              {error && <ErrorNotice {...error} />}
              <Button type="submit" className="w-full" disabled={loading}>{loading ? tx('Kaydediliyor…') : tx('Şifreyi sıfırla')}</Button>
            </Card>
          )}
          <Link className="block text-sm text-primary underline-offset-4 hover:underline" to="/login">{tx('Girişe dön')}</Link>
    </AuthLayout>
  )
}
