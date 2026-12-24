import { tx, useLanguage } from '@/lib/i18n'
import { useState } from 'react'
import { Field } from '@/components/ui/field'
import { FormDialog } from '@/components/ui/form-dialog'
import { TextInput } from '@/components/ui/text-input'
import { useSaveBandwidthProfile } from './hooks'
import type { BandwidthProfile, TransferScheduleWindowDto } from './types'
import { DAYS } from './schedule'
import { formatBandwidth, parseBandwidth } from './units'
import { formatTimeOnly } from '@/lib/format'
import { Select } from '@/components/ui/text-input'
import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'

export function ProfileDialog({ profile, minimum, maximum, onClose }: {
  profile?: BandwidthProfile | null; minimum: number; maximum: number; onClose: () => void
}) {
  useLanguage()
  const [name, setName] = useState(profile?.name ?? '')
  const [windows, setWindows] = useState<TransferScheduleWindowDto[]>(profile?.windows ? [...profile.windows] : [])
  const save = useSaveBandwidthProfile()

  const [day, setDay] = useState(1)
  const [startTime, setStartTime] = useState('09:00')
  const [endTime, setEndTime] = useState('18:00')
  const [rateText, setRateText] = useState('10')
  const [pause, setPause] = useState(false)

  const parsed = pause ? { bytesPerSecond: 0 } : parseBandwidth(rateText, minimum, maximum)
  const isRateValid = parsed !== null && !('error' in parsed)

  function addWindow() {
    if (!isRateValid || !startTime || !endTime || startTime === endTime) return
    const newWindow: TransferScheduleWindowDto = {
      dayOfWeek: day,
      startTime: startTime.length === 5 ? `${startTime}:00` : startTime,
      endTime: endTime.length === 5 ? `${endTime}:00` : endTime,
      bytesPerSecond: parsed.bytesPerSecond
    }
    setWindows([...windows, newWindow])
  }

  function removeWindow(index: number) {
    setWindows(windows.filter((_, i) => i !== index))
  }

  function submit() {
    if (!name.trim()) return
    save.mutate({ id: profile?.id, name: name.trim(), timeZoneId: profile?.timeZoneId ?? Intl.DateTimeFormat().resolvedOptions().timeZone, windows }, { onSuccess: onClose })
  }

  return (
    <FormDialog
      title={profile ? tx("Profili düzenle: {0}", { "0": profile.name }) : tx("Yeni bant genişliği profili")}
      description={tx("Profil statik sınırların yerine geçer; pencere dışında sınırsızdır. Duraklatma penceresi aktarımı saklar; devam ettirme manueldir.")}
      submitLabel={tx("Kaydet")}
      pendingLabel={tx("Kaydediliyor…")}
      pending={save.isPending}
      disabled={!name.trim()}
      error={save.error}
      onSubmit={submit}
      onClose={onClose}
    >
      <div className="space-y-4">
        <Field label={tx("Profil adı")} required>
          {control => <TextInput {...control}  value={name} onChange={e => setName(e.target.value)} placeholder={tx("Örn. Mesai Saatleri")} maxLength={200} required />}
        </Field>

        <Card tone="subtle" className="space-y-3">
          <h4 className="text-sm font-semibold text-foreground">{tx("Pencere ekle")}</h4>
          <Field label={tx("Pencere davranışı")}>
            {control => <Select {...control} value={pause ? 'pause' : 'limit'} onChange={e => setPause(e.target.value === 'pause')}>
              <option value="limit">{tx("Hız limiti")}</option>
              <option value="pause">{tx("Aktarımı duraklat")}</option>
            </Select>}
          </Field>
          <div className="grid grid-cols-1 gap-2 sm:grid-cols-2">
            <Field label={tx("Gün")}>
              {control => (
                <Select {...control} value={day} onChange={e => setDay(Number(e.target.value))}>
                  {DAYS.map(d => <option key={d.value} value={d.value}>{d.label()}</option>)}
                </Select>
              )}
            </Field>
            <Field label={tx("Başlangıç")}>
              {control => <TextInput {...control} type="time"  value={startTime} onChange={e => setStartTime(e.target.value)} />}
            </Field>
            <Field label={tx("Bitiş")}>
              {control => <TextInput {...control} type="time"  value={endTime} onChange={e => setEndTime(e.target.value)} />}
            </Field>
            <Field label={tx("Hız limiti")}>
              {control => (
                <div className="flex gap-1">
                  <TextInput {...control}  value={rateText} disabled={pause} onChange={e => setRateText(e.target.value)} />
                  <span>{tx('Mbit/sn')}</span>
                </div>
              )}
            </Field>
          </div>
          <Button variant="link" size="sm" type="button" onClick={addWindow} disabled={!isRateValid || !startTime || !endTime || startTime === endTime}>
            + {tx("Pencereyi listeye ekle")}
          </Button>
        </Card>

        {windows.length > 0 && (
          <div className="space-y-2">
            <h4 className="text-sm font-semibold text-foreground">{tx("Tanımlı Pencereler ({0})", { "0": windows.length })}</h4>
            <div className="max-h-40 overflow-y-auto space-y-1">
              {windows.map((w, idx) => (
                <div key={idx} className="flex items-center justify-between rounded-sm border border-border px-3 py-1.5 text-xs">
                  <span>
                    <strong>{DAYS.find(d => d.value === w.dayOfWeek)?.label()}</strong>: {formatTimeOnly(w.startTime)} - {formatTimeOnly(w.endTime)} &rarr; {w.bytesPerSecond === 0 ? tx("Aktarımı duraklat") : formatBandwidth(w.bytesPerSecond)}
                  </span>
                  <Button variant="destructive" size="sm" onClick={() => removeWindow(idx)}>{tx("Kaldır")}</Button>
                </div>
              ))}
            </div>
          </div>
        )}
      </div>
    </FormDialog>
  )
}
