import { existsSync, readFileSync } from 'node:fs'
import path from 'node:path'
import { describe, expect, it } from 'vitest'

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
    expect(indexHtml).toContain('rel="icon" type="image/x-icon" href="/favicon.ico"')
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

  it('ships an optimized favicon.svg and no unused icons.svg', () => {
    const svg = readBytes('public/favicon.svg')
    expect(svg.byteLength).toBeLessThan(9522)
    expect(svg.toString('utf8')).toContain('viewBox="0 0 48 46"')
    expect(existsSync(path.join(root, 'public/icons.svg'))).toBe(false)
  })

  it('has no stale CSP sha256 hash', () => {
    expect(securityHeaders).not.toContain('sha256-')
    expect(securityHeaders).toContain("script-src 'self'")
  })
})
