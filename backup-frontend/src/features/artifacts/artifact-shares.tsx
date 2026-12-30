import { useEffect, useRef, useState } from 'react'
import { tx, useLanguage } from '@/lib/i18n'
import { Button } from '@/components/ui/button'
import { Field } from '@/components/ui/field'
import { FormDialog } from '@/components/ui/form-dialog'
import { Notice } from '@/components/ui/notice'
import { Section } from '@/components/ui/section'
import { TextInput } from '@/components/ui/text-input'
import { useCreateShare, useShares } from '@/features/shares/hooks'
import { SHARE_DURATION_HOURS } from '@/features/shares/types'
import { ShareDurationSelect } from '@/features/shares/share-duration-select'
import { SharesTable } from '@/features/shares/shares-table'
import { useLargeScreen } from '@/hooks/use-large-screen'
import type { BackupArtifact } from './types'

export function ArtifactSharesSection({
  tenantId,
  artifact,
  readOnly = false,
}: {
  tenantId: string
  artifact: BackupArtifact
  readOnly?: boolean
}) {
  useLanguage()
  const large = useLargeScreen()
  const { data: rawShares, isPending, error, refetch } = useShares(tenantId, artifact.id)
  const shares = Array.isArray(rawShares) ? rawShares : []
  const createMutation = useCreateShare(tenantId, artifact.id)
  const [dialogOpen, setDialogOpen] = useState(false)
  const [durationHours, setDurationHours] = useState(24)
  const [reason, setReason] = useState('')
  const [notice, setNotice] = useState<string | null>(null)
  const sectionRef = useRef<HTMLDivElement>(null)
  useEffect(() => { if (!readOnly) sectionRef.current?.focus() }, [readOnly])

  const canCreate = artifact.replicas.some(
    (r) => r.verificationState === 'Verified' && r.status === 'Available'
  )

  function handleSubmit() {
    createMutation.mutate(
      { durationHours, reason: reason.trim() || undefined },
      {
        onSuccess: () => {
          setDialogOpen(false)
          setReason('')
          setDurationHours(24)
          setNotice(tx('Paylaşım başarıyla oluşturuldu.'))
        },
      }
    )
  }
  return (
    <div ref={sectionRef} tabIndex={-1} className="outline-none focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-ring">
    <Section flush
    title={tx('Paylaşımlar')}
    actions={readOnly || !large ? undefined :
      <Button
        size="sm"
        disabled={!canCreate}
        onClick={() => {
          createMutation.reset()
          setDialogOpen(true)
        }}
      >
        {tx('Paylaşım oluştur')}
      </Button>
    }>
      <div className="space-y-4">
        {!readOnly && !canCreate && (
          <Notice tone="info">
            {tx('İndirilebilir doğrulanmış bir kopya bulunmadığından paylaşım oluşturulamaz.')}
          </Notice>
        )}
        <SharesTable
          shares={shares}
          local
          showArtifact={false}
          readOnly={readOnly}
          isPending={isPending}
          error={error}
          onRetry={() => void refetch()}
          notice={notice}
          onNotice={setNotice}
          emptyMessage={tx('Bu yedek dosyası için henüz paylaşım bulunmuyor.')}
        />
      </div>

      {dialogOpen && (
        <FormDialog
          title={tx('Yeni paylaşım oluştur')}
          submitLabel={tx('Paylaşım oluştur')}
          pendingLabel={tx('Oluşturuluyor…')}
          pending={createMutation.isPending}
          error={createMutation.error}
          onSubmit={handleSubmit}
          onClose={() => setDialogOpen(false)}
        >
          <Notice tone="warning" title={tx('Platform yöneticisi bu yedek dosyasını indirebilir')}>
            {tx('Seçtiğiniz süre boyunca yedeğin tamamına erişir; süre dolunca erişim kapanır. İstediğiniz zaman “İptal et” ile paylaşımı geri alabilirsiniz.')}
          </Notice>
          <ShareDurationSelect label={tx('Süre')} hint={tx('Varsayılan: 24 saat.')} hours={SHARE_DURATION_HOURS} value={durationHours} onChange={setDurationHours} />
          <Field label={tx('Gerekçe (isteğe bağlı)')}>
            {(fieldProps) => (
              <TextInput
                {...fieldProps}
                value={reason}
                onChange={(e) => setReason(e.target.value)}
                placeholder={tx('Paylaşım gerekçesini yazın')}
              />
            )}
          </Field>
        </FormDialog>
      )}
    </Section>
    </div>
  )
}
