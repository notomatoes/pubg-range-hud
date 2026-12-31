import fs from 'node:fs'
import path from 'node:path'
import { fileURLToPath } from 'node:url'
import zlib from 'node:zlib'
import sharp from 'sharp'

const __dirname = path.dirname(fileURLToPath(import.meta.url))
const REPO_ROOT = path.resolve(__dirname, '..')
const DETAIL_DIR = path.join(REPO_ROOT, 'assets', 'source', 'detail')
const OUT_DIR = path.join(REPO_ROOT, 'assets', 'baked')

fs.mkdirSync(OUT_DIR, { recursive: true })

const MAPS = [
  { id: 'Baltic_Main', key: 'erangel', extent: 8160, hiFeat: 4096, hiRgb: 2048 },
  { id: 'Desert_Main', key: 'miramar', extent: 8160, hiFeat: 4096, hiRgb: 2048 },
  { id: 'Tiger_Main', key: 'taego', extent: 8160, hiFeat: 4096, hiRgb: 2048 },
  { id: 'Neon_Main', key: 'rondo', extent: 8160, hiFeat: 4096, hiRgb: 2048 },
  { id: 'DihorOtok_Main', key: 'vikendi', extent: 8160, hiFeat: 4096, hiRgb: 2048 },
  { id: 'Kiki_Main', key: 'deston', extent: 8160, hiFeat: 4096, hiRgb: 2048 },
  { id: 'Savage_Main', key: 'sanhok', extent: 4080, hiFeat: 2048, hiRgb: 2048 },
  { id: 'Chimera_Main', key: 'paramo', extent: 3060, hiFeat: 2048, hiRgb: 2048 },
  { id: 'Summerland_Main', key: 'karakin', extent: 2040, hiFeat: 2048, hiRgb: 2048 },
  { id: 'Heaven_Main', key: 'haven', extent: 1020, hiFeat: 2048, hiRgb: 2048 },
]

function extractFeatureFloat(rgba, w, h) {
  const n = w * h
  const gray = new Float32Array(n)
  for (let i = 0; i < n; i++) {
    const o = i * 4
    gray[i] = (0.299 * rgba[o] + 0.587 * rgba[o + 1] + 0.114 * rgba[o + 2]) / 255
  }
  const feat = new Float32Array(n)
  for (let y = 0; y < h; y++) {
    const row = y * w
    for (let x = 0; x < w; x++) {
      const idx = row + x
      let gVal = 0
      if (x > 0 && x < w - 1 && y > 0 && y < h - 1) {
        const gx =
          -gray[idx - w - 1] + gray[idx - w + 1] -
          2 * gray[idx - 1] + 2 * gray[idx + 1] -
          gray[idx + w - 1] + gray[idx + w + 1]
        const gy =
          -gray[idx - w - 1] - 2 * gray[idx - w] - gray[idx - w + 1] +
          gray[idx + w - 1] + 2 * gray[idx + w] + gray[idx + w + 1]
        gVal = Math.min(1, Math.hypot(gx, gy) * 0.5)
      }
      feat[idx] = gray[idx] * 0.45 + gVal * 0.55
    }
  }
  return feat
}

function quantizeFeature(feat) {
  const out = Buffer.allocUnsafe(feat.length)
  for (let i = 0; i < feat.length; i++) {
    const v = Math.round(feat[i] * 255)
    out[i] = v < 0 ? 0 : v > 255 ? 255 : v
  }
  return out
}

function normalizeVec128(feat) {
  const n = feat.length
  let sum = 0
  for (let i = 0; i < n; i++) sum += feat[i]
  const mean = sum / n
  const out = new Float32Array(n)
  let energy = 0
  for (let i = 0; i < n; i++) {
    const v = feat[i] - mean
    out[i] = v
    energy += v * v
  }
  const norm = Math.sqrt(energy)
  if (norm > 1e-8) {
    const inv = 1 / norm
    for (let i = 0; i < n; i++) out[i] *= inv
  }
  return out
}

function packRgb565(rgba, w, h) {
  const n = w * h
  const out = Buffer.allocUnsafe(n * 2)
  for (let i = 0; i < n; i++) {
    const o = i * 4
    const r = rgba[o] >> 3
    const g = rgba[o + 1] >> 2
    const b = rgba[o + 2] >> 3
    const val = (r << 11) | (g << 5) | b
    out.writeUInt16LE(val, i * 2)
  }
  return out
}

async function resizeRgba(srcPath, size) {
  const { data } = await sharp(srcPath)
    .resize(size, size, { fit: 'fill', kernel: sharp.kernel.lanczos3 })
    .ensureAlpha()
    .raw()
    .toBuffer({ resolveWithObject: true })
  return data
}

const thumbEntries = []

for (const m of MAPS) {
  const t0 = Date.now()
  const src = path.join(DETAIL_DIR, `${m.key}.webp`)
  const [rgba128, rgba256, rgba512, rgbaHiFeat, rgbaHiRgb] = await Promise.all([
    resizeRgba(src, 128),
    resizeRgba(src, 256),
    resizeRgba(src, 512),
    resizeRgba(src, m.hiFeat),
    resizeRgba(src, m.hiRgb),
  ])

  const vec128 = normalizeVec128(extractFeatureFloat(rgba128, 128, 128))
  const feat256 = quantizeFeature(extractFeatureFloat(rgba256, 256, 256))
  const feat512 = quantizeFeature(extractFeatureFloat(rgba512, 512, 512))
  const featHi = quantizeFeature(extractFeatureFloat(rgbaHiFeat, m.hiFeat, m.hiFeat))
  const rgb565Hi = packRgb565(rgbaHiRgb, m.hiRgb, m.hiRgb)

  // Header: "MBK1" (4) + extent (4) + hiFeatSize (4) + hiRgbSize (4) = 16 bytes
  const header = Buffer.alloc(16)
  header.write('MBK1', 0, 'ascii')
  header.writeInt32LE(m.extent, 4)
  header.writeInt32LE(m.hiFeat, 8)
  header.writeInt32LE(m.hiRgb, 12)

  const vec128Buf = Buffer.from(vec128.buffer, vec128.byteOffset, vec128.byteLength)
  const raw = Buffer.concat([header, vec128Buf, feat256, feat512, featHi, rgb565Hi])
  const gz = zlib.gzipSync(raw, { level: 6 })
  const outPath = path.join(OUT_DIR, `${m.key}.mbk.gz`)
  fs.writeFileSync(outPath, gz)

  thumbEntries.push({ id: m.id, vec128Buf })
  console.log(
    `${m.key.padEnd(10)} ${m.hiFeat}px feat + ${m.hiRgb}px rgb565 => ${(gz.length / 1024 / 1024).toFixed(2)} MB (${Date.now() - t0}ms)`,
  )
}

const thumbParts = []
const tHeader = Buffer.alloc(8)
tHeader.write('TMB1', 0, 'ascii')
tHeader.writeInt32LE(thumbEntries.length, 4)
thumbParts.push(tHeader)
for (const e of thumbEntries) {
  const idBytes = Buffer.from(e.id, 'utf8')
  const lenBuf = Buffer.alloc(4)
  lenBuf.writeInt32LE(idBytes.length, 0)
  thumbParts.push(lenBuf, idBytes, e.vec128Buf)
}
const thumbsPath = path.join(OUT_DIR, 'thumbs.bin')
fs.writeFileSync(thumbsPath, Buffer.concat(thumbParts))
console.log(`thumbs.bin => ${(fs.statSync(thumbsPath).size / 1024).toFixed(1)} KB`)
