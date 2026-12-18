import { existsSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import path from 'node:path'
import { describe, expect, it } from 'vitest'
import { iconVersion, versionIconLinks } from '../scripts/icon-version'

const root = path.resolve(import.meta.dirname, '..')
const read = (rel: string) => readFileSync(path.join(root, rel), 'utf8')
const readBytes = (rel: string) => readFileSync(path.join(root, rel))

const nginxMain = read('nginx.conf')
const nginxTraefik = read('nginx.traefik.conf')
const compression = read('snippets/compression.conf')
const staticCache = read('snippets/static-cache.conf')
const securityHeaders = read('snippets/security-headers.conf')
const indexHtml = read('index.html')

describe('frontend serving contract', () => {
  it('enables gzip for text assets in both nginx configs', () => {
    expect(compression).toContain('gzip on;')
    for (const type of ['text/html', 'text/css', 'application/javascript', 'application/json', 'image/svg+xml']) {
      expect(compression).toContain(type)
    }
    expect(nginxMain).toContain('include /etc/nginx/snippets/compression.conf;')
    expect(nginxTraefik).toContain('include /etc/nginx/snippets/compression.conf;')
  })

  it('serves hashed assets with long-lived immutable caching and index.html with no-cache', () => {
    expect(staticCache).toContain('location /assets/')
    expect(staticCache).toContain('Cache-Control "public, max-age=31536000, immutable"')
    expect(staticCache).toContain('location = /index.html')
    expect(staticCache).toContain('Cache-Control "no-cache"')
    expect(staticCache).toContain("sub_filter 'https://__PUBLIC_HOST__' 'https://$http_host';")
    expect(staticCache).toContain('application/manifest+json webmanifest;')
    expect(nginxMain).toContain('include /etc/nginx/snippets/static-cache.conf;')
    expect(nginxTraefik).toContain('include /etc/nginx/snippets/static-cache.conf;')
  })

  it('redirects http to https with a permanent 301 in both configs', () => {
    expect(nginxMain).toContain('return 301 https://$http_host$request_uri;')
    expect(nginxMain).not.toContain('=307')
    expect(nginxTraefik).toContain('$http_x_forwarded_proto')
    expect(nginxTraefik).toContain('return 301 https://$http_host$request_uri;')
  })

  it('serves a real robots.txt that allows the product page and disallows app paths', () => {
    const robots = read('public/robots.txt')
    expect(robots).toContain('Allow: /')
    for (const disallowed of ['/account/', '/tenants/', '/platform/', '/api/', '/hubs/']) {
      expect(robots).toContain(`Disallow: ${disallowed}`)
    }
    expect(robots).toMatch(/Sitemap: https:\/\//)
  })

  it('serves a sitemap.xml listing the public page', () => {
    const sitemap = read('public/sitemap.xml')
    expect(sitemap).toContain('<urlset')
    expect(sitemap).toMatch(/<loc>https:\/\//)
    expect(sitemap).toContain('</urlset>')
  })

  it('declares canonical, structured data, favicons and a manifest in index.html', () => {
    expect(indexHtml).toContain('<link rel="canonical" href="https://__PUBLIC_HOST__/" />')
    expect(indexHtml).toContain('type="application/ld+json"')
    expect(indexHtml).toContain('"@type": "SoftwareApplication"')
    expect(indexHtml).toContain('rel="icon" type="image/x-icon" href="/favicon.ico?v=%ICON_VERSION%"')
    expect(indexHtml).toContain('rel="apple-touch-icon" href="/apple-touch-icon.png"')
    expect(indexHtml).toContain('rel="manifest" href="/site.webmanifest"')
  })

  it('ships the full favicon set and a valid web manifest', () => {
    const ico = readBytes('public/favicon.ico')
    expect([ico[0], ico[1], ico[2], ico[3]]).toEqual([0, 0, 1, 0])
    const png = readBytes('public/apple-touch-icon.png')
    expect([...png.subarray(0, 4)]).toEqual([0x89, 0x50, 0x4e, 0x47])
    expect(existsSync(path.join(root, 'public/icon-192.png'))).toBe(true)
    expect(existsSync(path.join(root, 'public/icon-512.png'))).toBe(true)

    const manifest = JSON.parse(read('public/site.webmanifest')) as {
      name: string
      start_url: string
      icons: { src: string; sizes: string }[]
    }
    expect(manifest.name).toBe('backup-platform')
    expect(manifest.start_url).toBe('/')
    expect(manifest.icons.map((icon) => icon.sizes)).toEqual(expect.arrayContaining(['192x192', '512x512']))
    for (const icon of manifest.icons) {
      expect(existsSync(path.join(root, 'public', icon.src.replace(/^\//, '')))).toBe(true)
    }
  })

  it('ships a square neutral product mark as favicon.svg and no unused icons.svg', () => {
    const svg = readBytes('public/favicon.svg')
    const text = svg.toString('utf8')
    expect(svg.byteLength).toBeLessThan(9522)
    expect(text).toContain('viewBox="0 0 64 64"')
    const colors = new Set([...text.matchAll(/#[0-9a-fA-F]{6}/g)].map((m) => m[0].toLowerCase()))
    expect(colors).toEqual(new Set(['#171717', '#fafafa']))
    expect(text.toLowerCase()).not.toContain('#863bff')
    expect(existsSync(path.join(root, 'public/icons.svg'))).toBe(false)
  })

  it('derives every raster icon from the neutral mark at its declared size', () => {
    const pngSize = (rel: string) => {
      const buf = readBytes(rel)
      expect([...buf.subarray(0, 4)]).toEqual([0x89, 0x50, 0x4e, 0x47])
      return [buf.readUInt32BE(16), buf.readUInt32BE(20)]
    }
    expect(pngSize('public/apple-touch-icon.png')).toEqual([180, 180])
    expect(pngSize('public/icon-192.png')).toEqual([192, 192])
    expect(pngSize('public/icon-512.png')).toEqual([512, 512])

    const ico = readBytes('public/favicon.ico')
    const count = ico.readUInt16LE(4)
    const sizes = Array.from({ length: count }, (_, i) => {
      const w = ico[6 + i * 16]
      const h = ico[7 + i * 16]
      return [w === 0 ? 256 : w, h === 0 ? 256 : h]
    })
    expect(sizes).toEqual(expect.arrayContaining([[16, 16], [32, 32]]))
  })

  it('uses the neutral tile color instead of the Vite purple for theme colors', () => {
    expect(indexHtml).toContain('content="#171717"')
    expect(indexHtml).not.toContain('863bff')
    const manifest = JSON.parse(read('public/site.webmanifest')) as { theme_color: string }
    expect(manifest.theme_color).toBe('#171717')
  })

  it('has no stale CSP sha256 hash', () => {
    expect(securityHeaders).not.toContain('sha256-')
    expect(securityHeaders).toContain("script-src 'self'")
  })

  it('versions both icon links with the icon build version', () => {
    expect(indexHtml).toContain('href="/favicon.ico?v=%ICON_VERSION%"')
    expect(indexHtml).toContain('href="/favicon.svg?v=%ICON_VERSION%"')
    const version = iconVersion(path.join(root, 'public'))
    expect(version).toMatch(/^[0-9a-f]{12}$/)
    const rendered = versionIconLinks(indexHtml, version)
    expect(rendered).not.toContain('%ICON_VERSION%')
    expect(rendered).toContain(`href="/favicon.ico?v=${version}"`)
    expect(rendered).toContain(`href="/favicon.svg?v=${version}"`)
  })

  it('changes the icon version when an icon changes', () => {
    const dir = mkdtempSync(path.join(tmpdir(), 'icon-version-'))
    try {
      writeFileSync(path.join(dir, 'favicon.ico'), 'ico')
      writeFileSync(path.join(dir, 'favicon.svg'), 'svg')
      const before = iconVersion(dir)
      writeFileSync(path.join(dir, 'favicon.svg'), 'changed')
      expect(iconVersion(dir)).not.toBe(before)
    } finally {
      rmSync(dir, { recursive: true, force: true })
    }
  })

  it('caches the favicons and returns a plain 404 for a missing one', () => {
    for (const icon of ['favicon.ico', 'favicon.svg']) {
      const block = staticCache.match(new RegExp(`location = /${icon.replace('.', '\\.')} \\{[^}]*\\}`))?.[0]
      expect(block).toBeDefined()
      expect(block).toContain('Cache-Control "public, max-age=86400"')
      expect(block).toContain('try_files $uri =404;')
    }
  })
})
