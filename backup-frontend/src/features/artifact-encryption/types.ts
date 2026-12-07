import type { components } from '@/lib/api/generated'

export type EncryptionPolicy = 'Off' | 'Optional' | 'Required'


export type ArtifactEncryption = components['schemas']['ArtifactEncryptionView']

export type WrapKeyState = components['schemas']['TenantWrapKeyState']
export type WrapKey = components['schemas']['WrapKeyResponse']
export type WrapKeyList = components['schemas']['WrapKeyListResponse']
export type RotateWrapKeyResult = components['schemas']['RotateWrapKeyResponse']
export type RetireWrapKeyResult = components['schemas']['RetireWrapKeyResponse']

export type TenantEncryption = components['schemas']['TenantEncryptionResponse']
