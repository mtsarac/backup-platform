import { webcrypto } from 'node:crypto'
import { afterEach, describe, expect, it, vi } from 'vitest'
import {
  RecoveryKeyCryptoUnavailableError, downloadPrivateKey, generateRecoveryKeyPair, keyIdFromPrivatePem, keyIdFromPublicPem,
} from './recovery-key'

afterEach(() => vi.unstubAllGlobals())

function withoutCrypto() {
  vi.stubGlobal('crypto', {})
}

function withNodeCrypto() {
  vi.stubGlobal('crypto', webcrypto)
}

describe('recovery key crypto', () => {
  it('says so when the browser has no crypto support', async () => {
    withoutCrypto()
    await expect(generateRecoveryKeyPair()).rejects.toBeInstanceOf(RecoveryKeyCryptoUnavailableError)
  })

  it('generates a 4096-bit pair whose private key derives the public key id', async () => {
    withNodeCrypto()
    const { pair, privatePem } = await generateRecoveryKeyPair()

    expect(pair.publicPem).toMatch(/^-----BEGIN PUBLIC KEY-----\n/)
    expect(pair.keyId).toHaveLength(32)
    expect(await keyIdFromPublicPem(pair.publicPem)).toBe(pair.keyId)
    expect(await keyIdFromPrivatePem(privatePem)).toBe(pair.keyId)
  })

  it('detects a private key that belongs to another pair', async () => {
    withNodeCrypto()
    const first = await generateRecoveryKeyPair()
    const second = await generateRecoveryKeyPair()

    expect(await keyIdFromPrivatePem(second.privatePem)).not.toBe(first.pair.keyId)
  })
})

describe('private key download', () => {
  const privatePem = 'private-key-material\n'

  it('writes the private key through the save picker and reports a completed save', async () => {
    const write = vi.fn().mockResolvedValue(undefined)
    const close = vi.fn().mockResolvedValue(undefined)
    const showSaveFilePicker = vi.fn().mockResolvedValue({ createWritable: vi.fn().mockResolvedValue({ write, close }) })
    vi.stubGlobal('showSaveFilePicker', showSaveFilePicker)
    await expect(downloadPrivateKey(privatePem)).resolves.toBe(true)

    expect(showSaveFilePicker).toHaveBeenCalledWith(expect.objectContaining({ suggestedName: 'backup-recovery-private.pem' }))
    expect(write).toHaveBeenCalledWith(expect.any(Blob))
    expect(await (write.mock.calls[0]![0] as Blob).text()).toBe(privatePem)
    expect(close).toHaveBeenCalled()
  })

  it('reports a cancelled save dialog as not downloaded', async () => {
    vi.stubGlobal('showSaveFilePicker', vi.fn().mockRejectedValue(new DOMException('The user aborted a request.', 'AbortError')))

    await expect(downloadPrivateKey(privatePem)).resolves.toBe(false)
  })

  it('falls back to a download link where the save picker does not exist', async () => {
    const createObjectURL = vi.fn().mockReturnValue('blob:recovery')
    const revokeObjectURL = vi.fn()
    vi.stubGlobal('URL', { ...URL, createObjectURL, revokeObjectURL })
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {})

    await expect(downloadPrivateKey(privatePem)).resolves.toBe(true)

    expect(click).toHaveBeenCalled()
    expect(revokeObjectURL).toHaveBeenCalledWith('blob:recovery')
    click.mockRestore()
  })
})
