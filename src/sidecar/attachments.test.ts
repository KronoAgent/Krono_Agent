import { mkdtemp, readFile, rm } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { expect, it } from 'vitest'
import { parseAttachments, stageAttachments } from './attachments'

it('stages multiple binary originals larger than 64 KB under unique paths', async () => {
  const dir = await mkdtemp(join(tmpdir(), 'krono-attachment-test-'))
  try {
    const bytes = Buffer.alloc(90_000, 0x80)
    const file = { name: 'archive.zip', mediaType: null, base64: bytes.toString('base64') }
    const paths = await stageAttachments(parseAttachments([file, file]), dir)
    expect(new Set(paths).size).toBe(2)
    for (const path of paths) expect(await readFile(path)).toEqual(bytes)
    expect(() => parseAttachments([{ ...file, name: '..\\outside.zip' }])).toThrow('Invalid attachments')
  } finally {
    await rm(dir, { force: true, recursive: true })
  }
})

it('enforces per-file and batch limits on the worker side', () => {
  const file = { name: 'archive.zip', mediaType: null, base64: Buffer.alloc(10_000_000).toString('base64') }
  expect(parseAttachments([file, file, file])).toHaveLength(3)
  expect(() => parseAttachments([file, file, file, { ...file, base64: 'AA==' }])).toThrow('30 MB')
  expect(() => parseAttachments([{ ...file, base64: Buffer.alloc(10_000_001).toString('base64') }])).toThrow('10 MB')
  expect(() => parseAttachments(Array(25).fill({ ...file, base64: 'AA==' }))).toThrow('24 files')
})
