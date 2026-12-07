import type { components } from '@/lib/api/generated'

type Schemas = components['schemas']

export type Agent = Schemas['AgentResponse']
export type AgentDetail = Schemas['AgentResponse']
export type AgentCapability = Schemas['AgentCapabilityResponse']
export type EnrollmentPolicy = Schemas['EnrollmentPolicyResponse']
export type EnrollmentPolicyChange = Schemas['EnrollmentPolicyChangeResponse']
export type EnrollmentToken = Schemas['EnrollmentTokenResponse']
export type CreatedEnrollmentToken = Schemas['CreatedEnrollmentTokenResponse']
export type EnrollmentTokenStatus = Schemas['EnrollmentTokenStatusResponse']
export type AgentDistribution = Schemas['AgentDistributionStatusResponse']
