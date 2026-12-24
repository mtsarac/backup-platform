export const downloadAttemptsListConfig = {
  search: true,
  filters: { result: ['Completed', 'Failed', 'Cancelled', 'Refused'], shareId: 'text', artifactId: 'text', userId: 'text', tenantId: 'text' },
  sort: { first: { tenant: 'asc', artifact: 'asc', user: 'asc', startedAt: 'desc', endedAt: 'desc', result: 'asc', bytes: 'desc' }, default: { key: 'startedAt', dir: 'desc' } },
  pageKey: 'attempts-page',
  paramPrefix: 'attempts-',
} as const
