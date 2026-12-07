import type { components } from '@/lib/api/generated'
import type { createCredential, getAssertion } from './webauthn'

type Schemas = components['schemas']

export type UserProfile = Schemas['UserProfileResponse']
export type UserRole = UserProfile['role']
export type TenantMembership = Schemas['TenantMembershipResponse']
export type SessionStatus = Schemas['SessionResponse']
export type LoginChallengeResult = Schemas['LoginChallengeResponse']
export type SecurityStatus = Schemas['SecurityStatusResponse']
export type TotpSetup = Schemas['TotpSetupResponse']
export type RecoveryCodes = Schemas['RecoveryCodesResponse']
export type AccountSession = Schemas['AccountSessionResponse']
export type Passkey = Schemas['PasskeyResponse']
export type EmailRecovery = Schemas['EmailRecoveryResponse']
export type AntiforgeryToken = Schemas['AntiforgeryTokenResponse']
export type PasskeyAssertionOptions = Omit<Schemas['PasskeyOptionsResponse'], 'options'> & { options: Parameters<typeof getAssertion>[0] }
export type PasskeyCreationOptions = Omit<Schemas['PasskeyOptionsResponse'], 'options'> & { options: Parameters<typeof createCredential>[0] }
