import type { components } from '@/lib/api/generated'

export type EncryptionPolicy = 'Off' | 'Optional' | 'Required'


export type ArtifactEncryption = components['schemas']['ArtifactEncryptionView']

export type WrapKeyState = 'Active' | 'DecryptOnly' | 'Retired'
export interface WrapKey { version: number; keyId: string; state: WrapKeyState; createdAt: string; artifactCount: number }
export interface WrapKeyList { items: WrapKey[] }
export interface RotateWrapKeyResult { key: WrapKey; previousKey: WrapKey | null }

export type TenantEncryption = components['schemas']['TenantEncryptionResponse']
