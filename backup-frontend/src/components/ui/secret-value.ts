import { useState } from 'react'

export function useSecretValue() {
  const [value, set] = useState('')
  return { value, set, take() { const taken = value; set(''); return taken } }
}
