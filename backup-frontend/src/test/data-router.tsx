import { createContext, useContext, useState, type ReactNode } from 'react'
import { createMemoryRouter, RouterProvider } from 'react-router-dom'

const Page = createContext<ReactNode>(null)
const Slot = () => useContext(Page)

export function DataRouter({ children, path = '/' }: { children: ReactNode; path?: string }) {
  const [router] = useState(() => createMemoryRouter([{ path: '*', element: <Slot /> }], { initialEntries: [path] }))
  return <Page.Provider value={children}><RouterProvider router={router} /></Page.Provider>
}
