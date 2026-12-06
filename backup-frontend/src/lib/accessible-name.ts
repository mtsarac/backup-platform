import { currentLocale, tx } from '@/lib/i18n'

export function actionName(action: string, subject: string): string {
  return tx("{0} - {1}", { "0": action.charAt(0).toLocaleUpperCase(currentLocale()) + action.slice(1), "1": subject })
}
