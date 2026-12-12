import { readFileSync, readdirSync } from 'node:fs'
import { gzipSync } from 'node:zlib'
import path from 'node:path'
import { fileURLToPath } from 'node:url'

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..')
const dist = path.join(root, 'dist')
const html = readFileSync(path.join(dist, 'index.html'), 'utf8')
const refs = [...html.matchAll(/(?:src|href)="(\/assets\/[^"]+)"/g)].map((m) => m[1])
const entry = refs.find((r) => r.endsWith('.js'))
if (!entry) throw new Error('no entry script referenced by dist/index.html')
const initial = [...new Set(refs)]
const gzipBytes = (file) => gzipSync(readFileSync(path.join(dist, file))).length
const entryGzip = gzipBytes(entry)
const initialGzip = gzipBytes('index.html') + initial.reduce((sum, r) => sum + gzipBytes(r.slice(1)), 0)
const initialRaw = initial.reduce((sum, r) => sum + readFileSync(path.join(dist, r.slice(1))).length, readFileSync(path.join(dist, 'index.html')).length)
const lazyChunks = readdirSync(path.join(dist, 'assets')).filter((f) => f.endsWith('.js') && `/${path.join('assets', f)}` !== entry).length
console.log(`entry ${entry} gzip=${entryGzip} initial-gzip=${initialGzip} initial-raw=${initialRaw} other-js-chunks=${lazyChunks}`)
const failures = []
if (entryGzip >= 300_000) failures.push(`entry chunk gzip ${entryGzip} B is not under 300000 B`)
if (initialGzip >= 1_500_000) failures.push(`initial page gzip ${initialGzip} B is not under 1500000 B`)
if (initialRaw >= 1_500_000) failures.push(`initial page raw ${initialRaw} B is not under 1500000 B`)
if (lazyChunks === 0) failures.push('no lazy JS chunks besides the entry chunk')
if (failures.length) throw new Error(failures.join('; '))
