import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import './index.css'
import App from './App.tsx'
import { Providers } from './lib/providers'
import { loadFeatureFlags } from './features/feature-flags/feature-flags'
import { ThemeProvider } from './components/theme-provider'
import { LanguageLoadError } from './lib/i18n/load-error'
import { currentLanguage, loadLanguage } from './lib/i18n/runtime'

const root = createRoot(document.getElementById('root')!)
void Promise.all([loadLanguage(currentLanguage()), loadFeatureFlags()]).then(
  () => root.render(
    <StrictMode>
      <Providers>
        <App />
      </Providers>
    </StrictMode>,
  ),
  () => root.render(
    <ThemeProvider>
      <LanguageLoadError language={currentLanguage()} />
    </ThemeProvider>,
  ),
)
