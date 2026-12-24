import { tx, useLanguage } from '@/lib/i18n'
import { TechnicalDetails, type TechnicalItem } from '@/components/ui/technical-details'
import { formatDateTime } from '@/lib/format'
import { CapabilityList } from './capabilities'
import type { AgentDetail } from './types'

type TechnicalAgent = Partial<AgentDetail> & Pick<AgentDetail, 'agentId' | 'capabilities'>

function technicalItems(agent: TechnicalAgent): TechnicalItem[] {
  const date = (value: string | null | undefined) => value ? formatDateTime(value) : null
  return ([
    [tx("Bilgisayar kimliği"), agent.agentId],
    [tx("Platform"), agent.platform],
    [tx("İşletim sistemi"), agent.osDescription],
    [tx("Yedekleme programı sürümü"), agent.agentVersion],
    [tx("Protokol sürümü"), agent.protocolVersion],
    [tx("Çalışma ortamı"), agent.runtimeVersion],
    [tx("Yaşam döngüsü"), agent.status],
    [tx("Çalışma durumu"), agent.operationalStatus],
    [tx("Kayıt zamanı"), date(agent.enrolledAt)],
    [tx("Son durum sinyali"), date(agent.lastHeartbeatAt)],
    [tx("Son bağlantı"), date(agent.lastConnectedAt)],
    [tx("Yeteneklerin bildirilme zamanı"), date(agent.capabilitiesReportedAt)],
    [tx("Bildirilen yetenek revizyonu"), agent.capabilityRevision],
    [tx("Kaydedilen yetenek revizyonu"), agent.capabilitiesRevision],
  ] as const).flatMap(([label, value]) => value ? [{ label, value }] : [])
}

export function AgentTechnicalDetails({ agent, extra = [] }: { agent: TechnicalAgent; extra?: readonly TechnicalItem[] }) {
  useLanguage()
  return <TechnicalDetails items={[...technicalItems(agent), ...extra]}>
    <section className="space-y-3">
      <h2 className="text-sm font-semibold text-foreground">{tx("Bildirilen yetenekler")}</h2>
      {agent.capabilities.length ? <>
        <CapabilityList capabilities={agent.capabilities} />
        <p className="text-sm text-muted-foreground">{tx("Bilgisayar düzeyindeki destek, veritabanı sunucusunun gerçek desteğini garanti etmez; her yedekten önce ön kontrol yapılır.")}</p>
      </> : <p className="text-muted-foreground">{tx("Yetenekler henüz bildirilmedi.")}</p>}
    </section>
  </TechnicalDetails>
}
