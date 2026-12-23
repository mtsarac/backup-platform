import { useState } from 'react'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { Button } from '@/components/ui/button'
import { Notice } from '@/components/ui/notice'
import { SettingRow } from '@/components/ui/section'
import type { EmailRecovery } from '@/features/auth/types'
import { apiRequest } from '@/lib/api/client'
import { tx, useLanguage } from '@/lib/i18n'

export function EmailVerificationRow({ emailVerified }: { emailVerified: boolean }) {
  useLanguage()
  const cache = useQueryClient()
  const availability = useQuery({
    queryKey: ['auth', 'email-recovery'],
    queryFn: ({ signal }) => apiRequest<EmailRecovery>('auth/email-recovery', { signal }),
  })
  const [pending, setPending] = useState(false)
  const [sent, setSent] = useState(false)
  const [failed, setFailed] = useState(false)

  const send = async () => {
    setPending(true)
    setFailed(false)
    try {
      await apiRequest('auth/email-verification/request', { method: 'POST' })
      setSent(true)
      void cache.invalidateQueries({ queryKey: ['auth', 'security'] })
    } catch {
      setFailed(true)
    } finally {
      setPending(false)
    }
  }

  return <SettingRow name={tx('E-posta doğrulama')}
    value={<div className="space-y-1">
      <p>{emailVerified ? tx('Doğrulandı') : availability.data && !availability.data.available ? tx('Bu platformda kullanılamıyor') : tx('Doğrulanmadı')}</p>
      <p className="text-muted-foreground">{emailVerified
        ? tx('E-posta adresiniz doğrulandı; şifre sıfırlama bağlantıları bu adrese gönderilebilir.')
        : tx('Doğrulama isteğe bağlıdır. Şifre sıfırlama bağlantısı yalnızca doğrulanmış adreslere gönderilir.')}</p>
      {sent && <Notice tone="success">{tx('Doğrulama e-postası gönderildi. Bağlantı 24 saat geçerlidir.')}</Notice>}
      {failed && <Notice tone="warning">{tx('İşlem başarısız oldu.')}</Notice>}
    </div>}
    action={!emailVerified && availability.data?.available
      ? <Button variant="outline" size="sm" disabled={pending} onClick={() => { void send() }}>{tx('Doğrulama e-postası gönder')}</Button>
      : undefined} />
}
