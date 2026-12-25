import { describe, expect, it, vi } from 'vitest'
import { fireEvent, render, screen } from '@testing-library/react'
import { Button } from './button'

function setCut(span: Element, cut: boolean) {
  Object.defineProperty(span, 'scrollWidth', { configurable: true, value: cut ? 200 : 50 })
  Object.defineProperty(span, 'clientWidth', { configurable: true, value: 50 })
}

function tap(span: Element) {
  fireEvent.pointerDown(span, { pointerType: 'touch' })
  fireEvent.click(span)
}

describe('TooltipText', () => {
  it('runs the action on the first tap when the label is fully visible', () => {
    const onClick = vi.fn()
    render(<Button onClick={onClick}>Geri yüklemeyi iptal et</Button>)
    const span = document.querySelector('[data-slot="tooltip-truncate"]')!
    setCut(span, false)
    tap(span)
    expect(onClick).toHaveBeenCalledTimes(1)
    expect(screen.queryByRole('tooltip')).toBeNull()
  })

  it('shows the full text on the first tap of a cut label and runs the action on the second', () => {
    const onClick = vi.fn()
    render(<Button onClick={onClick}>Geri yüklemeyi iptal et</Button>)
    const span = document.querySelector('[data-slot="tooltip-truncate"]')!
    setCut(span, true)
    tap(span)
    expect(onClick).not.toHaveBeenCalled()
    expect(screen.getByRole('tooltip')).toHaveTextContent('Geri yüklemeyi iptal et')
    tap(span)
    expect(onClick).toHaveBeenCalledTimes(1)
    expect(screen.queryByRole('tooltip')).toBeNull()
  })

  it('does not show a tooltip on hover or focus when the label is fully visible', () => {
    const { container } = render(<Button>Geri yüklemeyi iptal et</Button>)
    const span = document.querySelector('[data-slot="tooltip-truncate"]')!
    setCut(span, false)
    fireEvent.mouseOver(span, { bubbles: true })
    expect(screen.queryByRole('tooltip')).toBeNull()
    fireEvent.focus(container.querySelector('button')!, { bubbles: true })
    expect(screen.queryByRole('tooltip')).toBeNull()
  })
})
