import { lstat, opendir, open, realpath } from 'node:fs/promises'
import { basename, join } from 'node:path'
import type { ExecutionContext } from '../types'

const maxEntries = 800
const maxFiles = 240
const previewBytes = 8192
const ignored = new Set(['.git', 'node_modules', 'bin', 'obj', 'dist', 'build', 'target', 'coverage', '.next', '.venv', 'venv', '__pycache__'])
const privateName = /(^\.env($|\.)|^\.npmrc$|^\.ssh$|credential|secret|\.(pem|key|pfx)$)/i
type Entry = { stamp: string; text: string; partial: boolean }

async function preview(path: string, size: number) {
  if (!size || privateName.test(basename(path))) return { text: '', partial: size > 0 }
  let handle
  try {
    handle = await open(path, 'r')
    const buffer = Buffer.alloc(Math.min(size, previewBytes))
    const { bytesRead } = await handle.read(buffer, 0, buffer.length, 0)
    const bytes = buffer.subarray(0, bytesRead)
    if (bytes.includes(0)) return { text: '', partial: true }
    const decoder = new TextDecoder('utf-8', { fatal: true })
    const text = decoder.decode(bytes, { stream: size > bytesRead })
    if (/\b(?:sk-[a-z0-9_-]{16,}|gh[pousr]_[a-z0-9]{16,}|AIza[a-z0-9_-]{30,})|-----BEGIN [A-Z ]*PRIVATE KEY-----/i.test(text) ||
        /\b(?:api[_-]?key|password|passwd|client[_-]?secret|access[_-]?token)["']?\s*[:=]\s*["']?[^"' \t\r\n]{6,}/i.test(text))
      return { text: '', partial: true }
    return { text, partial: size > bytesRead }
  } catch { return { text: '', partial: true } }
  finally { await handle?.close().catch(() => {}) }
}

async function snapshot(roots: string[], known?: Map<string, Entry>, signal?: AbortSignal) {
  const files = new Map<string, Entry>()
  const directories: string[] = []
  for (const root of roots) {
    const canonical = await realpath(root).catch(() => undefined)
    if (canonical && !directories.includes(canonical)) directories.push(canonical)
  }
  let entries = 0
  let partial = false
  const batch: string[] = []
  const collect = async () => {
    for (const result of await Promise.all(batch.splice(0).map(async path => {
      const info = await lstat(path).catch(() => undefined)
      if (!info?.isFile()) return undefined
      const stamp = [info.size, info.mtimeMs, info.ctimeMs].join(':')
      const previous = known?.get(path)
      return [path, previous?.stamp === stamp ? previous : { stamp, ...await preview(path, info.size) }] as const
    }))) {
      if (result) files.set(...result)
      else partial = true
    }
  }
  const visited = new Set<string>()
  while (directories.length > 0 && !signal?.aborted) {
    const directory = directories.shift()!
    if (visited.has(directory)) continue
    visited.add(directory)
    try {
      const entriesInDirectory = await opendir(directory)
      for await (const entry of entriesInDirectory) {
        if (++entries > maxEntries || files.size + batch.length >= maxFiles || signal?.aborted) { partial = true; break }
        const name = entry.name.toLowerCase()
        if (ignored.has(name) || entry.isSymbolicLink()) continue
        const path = join(directory, entry.name)
        if (entry.isDirectory() && !privateName.test(name)) directories.push(path)
        else if (entry.isFile()) {
          batch.push(path)
          if (batch.length === 12) await collect()
        }
      }
    } catch { partial = true }
    if (entries > maxEntries || files.size + batch.length >= maxFiles) { partial = true; break }
  }
  await collect()
  return { files, partial: partial || !!signal?.aborted }
}

const snapshots = new WeakMap<AbortSignal, Map<string, Entry>>()

export async function trackProjectChanges(context: ExecutionContext) {
  if (!context.emitFileChange || !context.projectDirs.length) return undefined
  const before = await snapshot(context.projectDirs, context.signal ? snapshots.get(context.signal) : undefined, context.signal)
  return async () => {
    const after = await snapshot(context.projectDirs, before.files)
    if (context.signal) snapshots.set(context.signal, after.files)
    if (before.partial || after.partial) context.emitFileTrackingPartial?.()
    for (const [path, current] of after.files) {
      const previous = before.files.get(path)
      if (previous === current || (!previous && before.partial)) continue
      if (previous && !previous.partial && !current.partial && previous.text === current.text) continue
      context.emitFileChange?.({ path, before: previous?.text ?? '', after: current.text,
        partial: previous?.partial || current.partial || undefined })
    }
    if (!after.partial) for (const [path, previous] of before.files) {
      if (!after.files.has(path)) context.emitFileChange?.({ path, before: previous.text, after: '', partial: previous.partial })
    }
  }
}
