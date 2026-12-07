import type { components } from '@/lib/api/generated'

type Schemas = components['schemas']

export type RestoreTarget = Schemas['RestoreTargetRequest']
export type RestoreOptions = Schemas['RestoreOptionsRequest']
export type RestoreOptionsView = Schemas['RestoreOptionsView']
export type StartRestoreRequest = Schemas['StartRestoreRequest']
export type StartRestoreVerificationRequest = Schemas['StartRestoreVerificationRequest']
export type StartRestorePrecheckRequest = Schemas['StartRestorePrecheckRequest']
export type StartRestoreDiscoveryRequest = Schemas['StartRestoreDiscoveryRequest']
export type RestoreProgress = Schemas['RestoreProgressView']
export type RestoreAttempt = Schemas['RestoreAttemptView']
export type VerificationResult = Schemas['RestoreVerificationResult']
export type RestoreCleanup = Schemas['RestoreCleanupView']
export type RestoreResult = Schemas['RestoreTaskResult']
export type RestoreView = Schemas['RestoreView']
export type RestoreStatus = RestoreView['status']
export type RestoreMode = RestoreView['mode']
export type RestoreTargetState = NonNullable<RestoreView['targetState']>
export type RestorePreCheckItem = Schemas['RestorePreCheckItemResult']
export type RestorePage = Schemas['RestorePageView']
export type RestoreTargetAgent = Schemas['RestoreTargetAgent']
export type RestoreConfiguredTarget = Schemas['RestoreTargetJob']
export type RestoreTargetsResponse = Schemas['RestoreTargets']
export type DatabaseLoginReference = Schemas['DatabaseLoginReferenceResponse']

export interface RestorePrefill { agentId: string; target: RestoreTarget; mode: RestoreMode; databaseName: string }
export interface StartRestoreVerificationVariables { artifactId: string; request: StartRestoreVerificationRequest; idempotencyKey: string }
export interface RestoreFilters { page?: number; pageSize?: number; status?: string; artifactId?: string; agentId?: string; purpose?: 'Verification' | 'All'; search?: string; sort?: string; dir?: 'asc' | 'desc' }
export interface StartRestoreVariables { artifactId: string; request: StartRestoreRequest; idempotencyKey: string }
export interface StartRestorePrecheckVariables { artifactId: string; request: StartRestorePrecheckRequest; idempotencyKey: string }
export interface StartRestoreDiscoveryVariables { artifactId: string; request: StartRestoreDiscoveryRequest; idempotencyKey: string }
