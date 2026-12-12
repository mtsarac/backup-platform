const turkish: Record<string, string> = { İ: 'i', I: 'i', ı: 'i', Ş: 's', ş: 's', Ğ: 'g', ğ: 'g', Ç: 'c', ç: 'c', Ö: 'o', ö: 'o', Ü: 'u', ü: 'u' }

export function foldSearch(text: string): string {
  return text.replace(/[İIıŞşĞğÇçÖöÜü]/g, letter => turkish[letter]!).toLowerCase().replaceAll('\u0307', '')
}
