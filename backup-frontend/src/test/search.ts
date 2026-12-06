import { fireEvent } from '@testing-library/react'

export function searchFor(box: HTMLElement, value: string) {
  fireEvent.change(box, { target: { value } })
  fireEvent.blur(box)
}
