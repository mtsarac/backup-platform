const RECOVERY_KEY_BITS = 4096
const RECOVERY_KEY_ALGORITHM = { name: 'RSA-OAEP', hash: 'SHA-256' } as const
export const RECOVERY_PRIVATE_KEY_FILE = 'backup-recovery-private.pem'

export class RecoveryKeyCryptoUnavailableError extends Error {
  constructor() { super('crypto_unavailable') }
}

export type RecoveryKeyPair = { publicPem: string; keyId: string }

function subtle(): SubtleCrypto {
  const value = globalThis.crypto?.subtle
  if (!value) throw new RecoveryKeyCryptoUnavailableError()
  return value
}

function binaryString(bytes: ArrayBuffer): string {
  let text = ''
  for (const byte of new Uint8Array(bytes)) text += String.fromCharCode(byte)
  return text
}

const toPem = (label: 'PUBLIC KEY' | 'PRIVATE KEY', der: ArrayBuffer) =>
  `-----BEGIN ${label}-----\n${(btoa(binaryString(der)).match(/.{1,64}/g) ?? []).join('\n')}\n-----END ${label}-----\n`

function pemDer(pem: string, label: 'PUBLIC KEY' | 'PRIVATE KEY'): Uint8Array<ArrayBuffer> {
  const match = pem.match(new RegExp(`-----BEGIN ${label}-----([\\s\\S]*?)-----END ${label}-----`))
  if (!match) throw new Error('invalid_pem')
  const text = atob(match[1]!.replace(/\s+/g, ''))
  const bytes = new Uint8Array(text.length)
  for (let index = 0; index < text.length; index++) bytes[index] = text.charCodeAt(index)
  return bytes
}

export async function keyIdFromSpki(spki: ArrayBuffer): Promise<string> {
  const digest = await subtle().digest('SHA-256', spki)
  return [...new Uint8Array(digest).slice(0, 16)].map(byte => byte.toString(16).padStart(2, '0')).join('')
}

export function keyIdFromPublicPem(publicPem: string): Promise<string> {
  return keyIdFromSpki(pemDer(publicPem, 'PUBLIC KEY').buffer)
}

export async function keyIdFromPrivatePem(privatePem: string): Promise<string> {
  const crypto = subtle()
  const privateKey = await crypto.importKey('pkcs8', pemDer(privatePem, 'PRIVATE KEY'), RECOVERY_KEY_ALGORITHM, true, ['decrypt'])
  const { n, e } = await crypto.exportKey('jwk', privateKey)
  if (!n || !e) throw new Error('invalid_pem')
  const publicKey = await crypto.importKey('jwk', { kty: 'RSA', n, e, alg: 'RSA-OAEP-256', ext: true }, RECOVERY_KEY_ALGORITHM, true, ['encrypt'])
  return keyIdFromSpki(await crypto.exportKey('spki', publicKey))
}

export async function generateRecoveryKeyPair(): Promise<{ pair: RecoveryKeyPair; privatePem: string }> {
  const crypto = subtle()
  const keys = await crypto.generateKey({ ...RECOVERY_KEY_ALGORITHM, modulusLength: RECOVERY_KEY_BITS, publicExponent: new Uint8Array([1, 0, 1]) }, true, ['encrypt', 'decrypt'])
  const spki = await crypto.exportKey('spki', keys.publicKey)
  return {
    pair: { publicPem: toPem('PUBLIC KEY', spki), keyId: await keyIdFromSpki(spki) },
    privatePem: toPem('PRIVATE KEY', await crypto.exportKey('pkcs8', keys.privateKey)),
  }
}

type SaveFilePicker = (options: { suggestedName: string; types: { description: string; accept: Record<string, string[]> }[] }) => Promise<{
  createWritable(): Promise<{ write(data: Blob): Promise<void>; close(): Promise<void> }>
}>

function saveFilePicker(): SaveFilePicker | undefined {
  const candidate: unknown = Reflect.get(globalThis, 'showSaveFilePicker')
  return typeof candidate === 'function' ? candidate as SaveFilePicker : undefined
}

export async function downloadPrivateKey(privatePem: string): Promise<boolean> {
  const blob = new Blob([privatePem], { type: 'application/x-pem-file' })
  const picker = saveFilePicker()
  if (picker) {
    try {
      const handle = await picker({ suggestedName: RECOVERY_PRIVATE_KEY_FILE, types: [{ description: 'PEM', accept: { 'application/x-pem-file': ['.pem'] } }] })
      const writable = await handle.createWritable()
      await writable.write(blob)
      await writable.close()
      return true
    } catch (error) {
      if (error instanceof DOMException && error.name === 'AbortError') return false
      throw error
    }
  }
  const url = URL.createObjectURL(blob)
  try {
    const link = document.createElement('a')
    link.href = url
    link.download = RECOVERY_PRIVATE_KEY_FILE
    link.click()
  } finally {
    URL.revokeObjectURL(url)
  }
  return true
}
