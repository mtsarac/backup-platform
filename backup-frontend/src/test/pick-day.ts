import { screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'

const MONTHS_TR = ['Ocak', 'Şubat', 'Mart', 'Nisan', 'Mayıs', 'Haziran', 'Temmuz', 'Ağustos', 'Eylül', 'Ekim', 'Kasım', 'Aralık']

export async function pickDay(label: string, iso: string, pattern: RegExp) {
  if (!screen.queryByRole('region', { name: label })) await userEvent.click(screen.getByRole('button', { name: /^Tarih aralığı/ }))
  const scope = within(await screen.findByRole('region', { name: label }))
  const [targetYear, targetMonth] = iso.split('-').map(Number)
  for (let i = 0; i < 48; i++) {
    const day = scope.queryByRole('button', { name: pattern })
    if (day && !(day as HTMLButtonElement).disabled) { await userEvent.click(day); return }
    const heading = scope.queryByText(/^\S+ \d{4}$/)?.textContent?.trim() ?? ''
    const [monthName, year] = heading.split(/\s+/)
    const current = Number(year) * 12 + MONTHS_TR.indexOf(monthName ?? '')
    const target = targetYear! * 12 + (targetMonth! - 1)
    await userEvent.click(scope.getByRole('button', { name: `${label} ${target >= current ? 'Sonraki ay' : 'Önceki ay'}` }))
  }
  throw new Error(`day not found: ${pattern}`)
}
