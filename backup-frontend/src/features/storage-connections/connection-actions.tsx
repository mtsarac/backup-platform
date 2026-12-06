import { currentLocale, tx, useLanguage } from '@/lib/i18n'
import { useState } from 'react'
import { MoreHorizontal } from 'lucide-react'
import { Button } from '@/components/ui/button'
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuTrigger } from '@/components/ui/dropdown-menu'
import { useLargeScreen } from '@/hooks/use-large-screen'
import { ConfirmDialog } from '@/components/ui/confirm-dialog'
import { EditConnectionDialog, SecretDialog } from './connection-dialogs'
import { useGoogleDriveDisconnect, type ConnectionOps } from './hooks'
import { GoogleOAuthNotice } from './google-oauth-flow'
import { useGoogleOAuth } from './use-google-oauth'
import { connectionDisplayName, disableEffects, enableEffect } from './labels'
import type { ConnectionView, ProviderDescriptor, SecretField } from './types'
import { errorMessage } from '@/lib/api/failure-messages'
import { actionName } from '@/lib/accessible-name'

export type ActionGroup = 'edit' | 'test' | 'credentials' | 'toggle' | 'delete'
interface ActionItem { key: string; text: string; aria: string; disabled?: boolean; title?: string; destructive?: boolean; run: () => void }
type Dialog = 'edit' | 'secret' | 'clearSecret' | 'toggle' | 'delete' | 'disconnectGoogle'

/** The descriptor's secret fields, or the names the connection reports when the provider catalog is not loaded. */
function secretFieldsOf(connection: ConnectionView, descriptor?: ProviderDescriptor): readonly SecretField[] {
  return descriptor?.secretFields ?? connection.secretFieldNames.map((name) => ({ name, label: name, required: false }))
}

/**
 * Mobile is view-only, so nothing renders on a small screen. Every button follows `connection.permissions` and nothing else: the API computed them for this caller on this route, so the same component
 * serves a tenant user and a PlatformAdmin.
 */
export function ConnectionActions({ connection, descriptor, ops, show = ['edit', 'test', 'credentials', 'toggle', 'delete'], menu = false }: { connection: ConnectionView; descriptor?: ProviderDescriptor; ops: ConnectionOps; show?: readonly ActionGroup[]; menu?: boolean }) {
  useLanguage()
  const large = useLargeScreen()
  const [dialog, setDialog] = useState<Dialog | null>(null)
  const { permissions } = connection
  const secretFields = secretFieldsOf(connection, descriptor)
  const testing = ops.test.isPending && ops.test.variables?.id === connection.id
  const testError = ops.test.error && ops.test.variables?.id === connection.id ? errorMessage(ops.test.error, 'storageConnection') : undefined
  const close = () => setDialog(null)
  const label = (text: string) => actionName(text, connectionDisplayName(connection))
  // The platform controls only the lock; tenants control only their own preference.
  const toggledOn = ops.scope === 'platform' ? !connection.administrativelyDisabled : connection.enabled
  const toggleLabel = ops.scope === 'platform' ? (toggledOn ? tx('Platform kilidi koy') : tx('Platform kilidini kaldır')) : (toggledOn ? tx('Devre dışı bırak') : tx('Etkinleştir'))
  const cannotEnable = ops.scope === 'tenant' && connection.administrativelyDisabled && !connection.enabled

  function open(next: Dialog, reset: () => void) {
    reset()
    setDialog(next)
  }
  const { start: startGoogleOAuth, connect: connectGoogle, outcome: googleOutcome } = useGoogleOAuth(ops)
  const disconnectGoogle = useGoogleDriveDisconnect()

  const items: ActionItem[] = []
  if (show.includes('edit') && (permissions.canEdit || permissions.canSetQuotaScope)) items.push({ key: 'edit', text: tx('Düzenle'), aria: tx('düzenle'), run: () => open('edit', ops.update.reset) })
  if (show.includes('toggle') && permissions.canToggle) items.push({ key: 'toggle', text: toggleLabel, aria: toggleLabel.toLocaleLowerCase(currentLocale()), disabled: cannotEnable, title: cannotEnable ? tx('Platform kilidi kaldırılmadan etkinleştirilemez') : undefined, run: () => open('toggle', ops.setEnabled.reset) })
  if (show.includes('test') && permissions.canTest) items.push({ key: 'test', text: testing ? tx('Test ediliyor…') : tx('Test et'), aria: tx('test et'), disabled: testing, run: () => ops.test.mutate(connection) })
  if (show.includes('credentials') && permissions.canManageSecret) {
    if (connection.providerType === 'google-drive') {
      items.push({ key: 'google', text: connectGoogle.isPending ? tx('Yönlendiriliyor…') : connection.hasSecret ? tx('Yeniden bağla') : tx('Google hesabını bağla'), aria: connection.hasSecret ? tx('yeniden bağla') : tx('google hesabını bağla'), disabled: connectGoogle.isPending, run: () => startGoogleOAuth(connection) })
      if (connection.hasSecret) items.push({ key: 'disconnect', text: tx('Bağlantıyı kes'), aria: tx('bağlantıyı kes'), run: () => open('disconnectGoogle', disconnectGoogle.reset) })
    } else {
      if (secretFields.length > 0) items.push({ key: 'secret', text: connection.hasSecret ? tx('Kimlik bilgisini yenile') : tx('Kimlik bilgisi ayarla'), aria: connection.hasSecret ? tx('kimlik bilgisini yenile') : tx('kimlik bilgisi ayarla'), run: () => open('secret', ops.setSecret.reset) })
      if (connection.hasSecret) items.push({ key: 'clear', text: tx('Kimlik bilgisini temizle'), aria: tx('kimlik bilgisini temizle'), run: () => open('clearSecret', ops.clearSecret.reset) })
    }
  }
  if (show.includes('delete') && permissions.canDelete) items.push({ key: 'delete', text: tx('Sil'), aria: tx('sil'), destructive: true, run: () => open('delete', ops.remove.reset) })

  if (!large) return null
  return <div className="space-y-2">
    {menu
      ? items.length > 0 && <DropdownMenu>
        <DropdownMenuTrigger render={<Button size="icon" variant="ghost" aria-label={label(tx('İşlemler'))} />}>
          <MoreHorizontal aria-hidden="true" className="size-4" />
        </DropdownMenuTrigger>
        <DropdownMenuContent>
          {items.map((item) => <DropdownMenuItem key={item.key} variant={item.destructive ? 'destructive' : undefined} disabled={item.disabled} title={item.title} onClick={item.run}>{item.text}</DropdownMenuItem>)}
        </DropdownMenuContent>
      </DropdownMenu>
      : <div className="flex flex-wrap gap-2">
        {items.map((item) => <Button key={item.key} variant={item.destructive ? 'destructive' : 'outline'} size="sm" aria-label={label(item.aria)} disabled={item.disabled} title={item.title} onClick={item.run}>{item.text}</Button>)}
      </div>}
    {show.includes('test') && testError && <p role="alert" className="text-sm text-error">{testError}</p>}
    {show.includes('credentials') && Boolean(connectGoogle.error) && <p role="alert" className="text-sm text-error">{errorMessage(connectGoogle.error, 'storageConnection')}</p>}
    {show.includes('credentials') && <GoogleOAuthNotice outcome={googleOutcome} />}

    {dialog === 'edit' && <EditConnectionDialog connection={connection} configFields={descriptor?.configFields ?? []} ops={ops} onClose={close} />}
    {dialog === 'secret' && <SecretDialog connection={connection} fields={secretFields} ops={ops} onClose={close} />}
    <ConfirmDialog open={dialog === 'clearSecret'} onClose={close} title={tx("“{0}” kimlik bilgisi temizlensin mi?", { "0": connectionDisplayName(connection) })} confirmLabel={tx("Kimlik bilgisini temizle")}
      consequence={{
        what: tx("Kayıtlı kimlik bilgisi silinir. Yeniden ayarlanana kadar bu depolamaya erişim gerektiren işlemler başarısız olabilir."),
        who: tx("Bu depolamayı kullanan yedekleme işleri ve geri yüklemeler etkilenir."),
        reversible: tx("Evet. Yeni bir kimlik bilgisi ayarlayabilirsiniz; silinen değer geri gelmez."),
      }}
      pending={ops.clearSecret.isPending} error={ops.clearSecret.error} errorScope="storageConnection"
      onConfirm={() => ops.clearSecret.mutate(connection, { onSuccess: close })} />
    <ConfirmDialog open={dialog === 'toggle'} onClose={close} title={ops.scope === 'platform' ? `“${connectionDisplayName(connection)}”: ${toggleLabel.toLocaleLowerCase(currentLocale())}?` : connection.enabled ? tx("“{0}” devre dışı bırakılsın mı?", { "0": connectionDisplayName(connection) }) : tx("“{0}” etkinleştirilsin mi?", { "0": connectionDisplayName(connection) })}
      confirmLabel={toggleLabel}
      consequence={{
        what: <>
          {ops.scope === 'platform' && <span className="block">{tx("Yalnızca platform kilidi değişir; sahibin etkin / devre dışı tercihi korunur.")}</span>}
          {toggledOn
            ? disableEffects.map((effect) => <span key={effect} className="mt-1 block">• {tx(effect)}</span>)
            : <span className="block">{ops.scope === 'platform' && !connection.enabled ? tx('Kilit kalksa da sahip tercihi devre dışı olduğu için yeni backup başlatılamaz.') : tx(enableEffect)}</span>}
        </>,
        who: tx("Bu depolamayı kullanan yedekleme işleri etkilenir."),
        reversible: tx("Evet. Bu ayarı istediğiniz zaman geri değiştirebilirsiniz."),
      }}
      pending={ops.setEnabled.isPending} error={ops.setEnabled.error} errorScope="storageConnection"
      onConfirm={() => { if (!cannotEnable) ops.setEnabled.mutate({ connection, enabled: !toggledOn }, { onSuccess: close }) }} />
    <ConfirmDialog destructive name={connection.name} open={dialog === 'delete'} onClose={close} title={tx("“{0}” silinsin mi?", { "0": connectionDisplayName(connection) })} confirmLabel={tx("Bağlantıyı sil")}
      consequence={{
        what: tx("Bağlantı kalıcı olarak silinir. Bir yedek kopyası veya yedekleme işi hâlâ bu bağlantıyı kullanıyorsa silinemez; önce bunların başka bir depolamaya taşınması gerekir."),
        who: tx("Bu bağlantıyı kullanan yedekleme işleri ve kopyalar etkilenir."),
        reversible: tx("Hayır. Bağlantıyı yeniden eklemeniz gerekir."),
      }}
      pending={ops.remove.isPending} error={ops.remove.error} errorScope="storageConnection"
      onConfirm={() => ops.remove.mutate(connection, { onSuccess: close })} />
    <ConfirmDialog open={dialog === 'disconnectGoogle'} onClose={close} title={tx("“{0}” Google bağlantısı kesilsin mi?", { "0": connectionDisplayName(connection) })} confirmLabel={tx("Bağlantıyı kes")}
      consequence={{
        what: tx("Kayıtlı Google erişim izni iptal edilir. Yeniden yetkilendirilene kadar bu depolamaya erişim gerektiren işlemler başarısız olabilir."),
        who: tx("Aynı Google hesabını ve uygulamayı kullanan diğer bağlantıların da erişimi iptal olabilir; bunların yeniden yetkilendirilmesi gerekir."),
        reversible: tx("Evet. Google hesabını yeniden bağlayarak erişimi geri verebilirsiniz."),
      }}
      pending={disconnectGoogle.isPending} error={disconnectGoogle.error} errorScope="storageConnection"
      onConfirm={() => disconnectGoogle.mutate({ tenantId: connection.tenantId, connectionId: connection.id }, { onSuccess: close })} />
  </div>
}
