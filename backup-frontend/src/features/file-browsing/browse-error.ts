import { tx } from '@/lib/i18n'

export function browseFailureMessage(errorCode?: string | null): string {
  if (errorCode === 'access_denied') return tx('Bu klasörü açma izni yok.')
  return tx('Klasörler listelenemedi. Bilgisayarın çevrimiçi olduğundan emin olun.')
}
