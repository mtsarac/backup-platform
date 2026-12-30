import { useId, useState, type FormEvent } from 'react'
import { tx, useLanguage } from '@/lib/i18n'
import { Button } from '@/components/ui/button'
import { Field } from '@/components/ui/field'
import { ErrorNotice, Notice } from '@/components/ui/notice'
import { Fact, Facts, Section } from '@/components/ui/section'
import { TextInput } from '@/components/ui/text-input'
import { issueRecoveryFile, type RecoveryFileHandover } from '@/features/platform/api'

const RECOVERY_FILE_NAME = 'backup-recovery-file.pem'

function downloadRecoveryFile(file: string) {
  const url = URL.createObjectURL(new Blob([file], { type: 'application/x-pem-file' }))
  try {
    const link = document.createElement('a')
    link.href = url
    link.download = RECOVERY_FILE_NAME
    link.click()
  } finally {
    URL.revokeObjectURL(url)
  }
}

export function RecoveryFileForm() {
  const formId = useId()
  useLanguage()
  const [password, setPassword] = useState('')
  const [handover, setHandover] = useState<RecoveryFileHandover | null>(null)
  const [pending, setPending] = useState(false)
  const [error, setError] = useState<unknown>(null)

  async function submit(event: FormEvent) {
    event.preventDefault()
    if (pending || !password.trim()) return
    setPending(true)
    setError(null)
    try {
      const data = await issueRecoveryFile(password)
      setHandover(data)
      setPassword('')
    } catch (caught) {
      setError(caught)
    } finally {
      setPending(false)
    }
  }

  return <Section title={tx('Kurtarma dosyası')} description={tx('Platformun acil durum kurtarma dosyasını ve kodunu oluşturun veya yenileyin.')}>
    <div className="max-w-2xl space-y-4">
      <ul className="list-disc space-y-1 pl-5 text-sm text-muted-foreground">
        <li>{tx('Dosyayı ve kodu farklı yerlerde saklayın.')}</li>
        <li>{tx('Yeni dosya ve kod eski ve yeni tüm yedekleri açar.')}</li>
        <li>{tx('Eski dosya eski koduyla çalışmaya devam eder.')}</li>
      </ul>
      <form id={formId} onSubmit={submit} noValidate className="space-y-4">
        <Field label={tx('Mevcut şifreniz')} hint={tx('Dosyayı oluşturmadan veya yenilemeden önce mevcut şifrenizi doğrulayın.')} required>
          {control => <TextInput {...control} type="password" autoComplete="current-password" value={password}
            onChange={event => { setPassword(event.target.value); setError(null) }} />}
        </Field>
        <Button type="submit" disabled={pending || !password.trim()}>
          {pending ? tx('Oluşturuluyor…') : handover ? tx('Yeni dosya ve kod oluştur') : tx('Kurtarma dosyasını oluştur')}
        </Button>
      </form>
      {Boolean(error) && <ErrorNotice error={error} />}
      {handover && <Notice tone="success" title={handover.created ? tx('Kurtarma dosyası oluşturuldu.') : tx('Kurtarma dosyası yenilendi.')}>
        <div className="space-y-3">
          <Facts columns={1}>
            <Fact label={tx('Kurtarma kodu')} hint={tx('Bu kod yalnızca bir kez gösterilir. Kaydettikten sonra tekrar görüntülenemez.')}>
              <code className="font-mono text-base">{handover.code}</code>
            </Fact>
          </Facts>
          <Button type="button" variant="outline" onClick={() => downloadRecoveryFile(handover.file)}>{tx('Kurtarma dosyasını indir')}</Button>
        </div>
      </Notice>}
    </div>
  </Section>
}
