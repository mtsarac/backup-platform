import type { UserEvent } from '@testing-library/user-event'
import { screen } from '@testing-library/react'

export async function chooseOption(user: UserEvent, trigger: HTMLElement, option: string | RegExp) {
  await user.click(trigger)
  await user.click(await screen.findByRole('option', { name: option }))
}
