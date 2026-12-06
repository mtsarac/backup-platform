import { tx, useLanguage } from '@/lib/i18n'
import { Fact } from '@/components/ui/section'
import { formatLabels, recipientLabels } from './labels'
import type { ArtifactEncryption } from './types'

export function KeyId({ value }: { value: string }) {
  return <code title={value} className="font-mono text-sm">{value.slice(0, 12)}…</code>
}

export function ArtifactEncryptionFacts({ encryption }: { encryption: ArtifactEncryption | null | undefined }) {
  useLanguage()
  if (!encryption) return <Fact label={tx("Şifreleme")}>{formatLabels['v1-plain']}</Fact>
  const platformRecovery = encryption.recipients.some(recipient => recipient.type === 'platform-recovery')
  return <>
    <Fact label={tx("Şifreleme")}>{formatLabels[encryption.format]}</Fact>
    <Fact label={tx("Anahtar sürümü")}>{encryption.keyVersion} · <KeyId value={encryption.keyId} /></Fact>
    <Fact label={tx("Platform kurtarma alıcısı")}>{platformRecovery ? tx('Var') : tx('Yok')}</Fact>
    <Fact label={tx("Alıcılar")}><ul className="space-y-0.5">{encryption.recipients.map(recipient => <li key={`${recipient.type}:${recipient.keyId}`}>{recipientLabels[recipient.type]} · v{recipient.keyVersion} · <KeyId value={recipient.keyId} /></li>)}</ul></Fact>
  </>
}
