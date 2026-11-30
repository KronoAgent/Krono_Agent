import { mkdtemp, mkdir, rm, writeFile } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { basename, join } from 'node:path'
import { expect, it } from 'vitest'
import type { ExecutionContext } from '../types'
import { trackProjectChanges } from './project-changes'

it('reports edits, additions and deletions without previewing private or generated files', async () => {
  const folder = await mkdtemp(join(tmpdir(), 'krono-project-changes-'))
  const at = (name: string) => join(folder, name)
  try {
    await mkdir(at('node_modules'))
    await writeFile(at('edit.txt'), 'old\n')
    await writeFile(at('delete.txt'), 'deleted\n')
    await writeFile(at('.env'), 'fixture metadata')
    await writeFile(at('node_modules/generated.txt'), 'generated before')
    const changes: Parameters<NonNullable<ExecutionContext['emitFileChange']>>[0][] = []
    const report = await trackProjectChanges({
      projectDirs: [folder], permissions: 'full',
      requestApproval: async () => ({ approved: false }),
      emitProgress: () => {},
      emitFileChange: change => changes.push({ ...change, path: basename(change.path) }),
    })
    await writeFile(at('edit.txt'), 'updated\n')
    await writeFile(at('add.txt'), 'first\nsecond\n')
    await rm(at('delete.txt'))
    await writeFile(at('.env'), 'changed fixture metadata')
    await writeFile(at('node_modules/generated.txt'), 'generated after')
    await report?.()
    expect(changes.sort((a, b) => a.path.localeCompare(b.path))).toEqual([
      { path: '.env', before: '', after: '', partial: true },
      { path: 'add.txt', before: '', after: 'first\nsecond\n' },
      { path: 'delete.txt', before: 'deleted\n', after: '', partial: false },
      { path: 'edit.txt', before: 'old\n', after: 'updated\n' },
    ])
  } finally {
    await rm(folder, { recursive: true, force: true })
  }
})
