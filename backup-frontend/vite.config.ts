import path from 'node:path'
import tailwindcss from '@tailwindcss/vite'
import react from '@vitejs/plugin-react'
import { i18nCatalog } from './scripts/i18n-catalog.ts'
import { defineConfig, type Plugin } from 'vite'
import { iconVersion, versionIconLinks } from './scripts/icon-version.ts'

function versionedIconLinks(): Plugin {
  const version = iconVersion(path.resolve(import.meta.dirname, 'public'))
  return {
    name: 'versioned-icon-links',
    transformIndexHtml: (html) => versionIconLinks(html, version),
  }
}

// https://vite.dev/config/
export default defineConfig({
  plugins: [react(), tailwindcss(), versionedIconLinks(), i18nCatalog()],
  server: {
    proxy: {
      '/api': {
        target: process.env.BACKUP_API_PROXY_TARGET ?? 'https://localhost:5001',
        secure: process.env.BACKUP_API_PROXY_INSECURE !== 'true',
        changeOrigin: true,
      },
      '/hubs': {
        target: process.env.BACKUP_API_PROXY_TARGET ?? 'https://localhost:5001',
        secure: process.env.BACKUP_API_PROXY_INSECURE !== 'true',
        changeOrigin: true,
        ws: true,
      },
    },
  },
  resolve: {
    alias: {
      '@': path.resolve(import.meta.dirname, './src'),
    },
  },
})
