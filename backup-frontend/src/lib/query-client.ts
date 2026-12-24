import { MutationCache, QueryClient } from '@tanstack/react-query'
import { ApiError } from './api/client'
import { DesktopRequiredError, desktopActionInProgress, isLargeScreen } from './desktop-only'

export function createQueryClient() {
  return new QueryClient({
    mutationCache: new MutationCache({
      onMutate: (_variables, mutation) => {
        if (mutation.meta?.desktopException) return
        if (desktopActionInProgress()) return
        if (!isLargeScreen()) throw new DesktopRequiredError()
      },
    }),
    defaultOptions: {
      queries: {
        refetchOnWindowFocus: false,
        retry: (count, error) => count < 1 && !(error instanceof ApiError && error.status >= 400 && error.status < 500),
        staleTime: 30_000,
      },
    },
  })
}

export const queryClient = createQueryClient()
