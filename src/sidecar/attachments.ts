import { writeFile } from 'node:fs/promises'
import { join } from 'node:path'
import { z } from 'zod'

const maxFileBytes = 10_000_000
const maxMessageBytes = 30_000_000
const Attachment = z.object({
  name: z.string().min(1).max(255).refine(name => !/[<>:"/\\|?*\x00-\x1f]/.test(name)),
  mediaType: z.enum([
    'image/png', 'image/jpeg', 'image/webp', 'image/gif', 'text/plain', 'text/csv', 'text/tab-separated-values', 'application/pdf',
    'application/msword', 'application/vnd.openxmlformats-officedocument.wordprocessingml.document',
    'application/rtf', 'application/vnd.oasis.opendocument.text', 'application/vnd.ms-excel',
    'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet', 'application/vnd.ms-powerpoint',
    'application/vnd.openxmlformats-officedocument.presentationml.presentation',
  ]).nullable(),
  base64: z.string().max(Math.ceil(maxFileBytes / 3) * 4),
})
const Attachments = z.array(Attachment).max(24)
export type Attachment = z.infer<typeof Attachment>

export function parseAttachments(input: unknown): Attachment[] {
  const parsed = Attachments.safeParse(input)
  if (!parsed.success) throw new Error('Invalid attachments. Choose up to 24 files, each up to 10 MB.')
  let total = 0
  for (const file of parsed.data) {
    const bytes = Buffer.from(file.base64, 'base64')
    if (bytes.length > maxFileBytes || bytes.toString('base64') !== file.base64)
      throw new Error('Invalid attachment data or file larger than 10 MB.')
    if (file.mediaType === 'image/png' && !bytes.subarray(0, 8).equals(Buffer.from('89504e470d0a1a0a', 'hex')))
      throw new Error('Invalid PNG attachment.')
    total += bytes.length
    if (total > maxMessageBytes) throw new Error('Attachments can total up to 30 MB per message.')
  }
  return parsed.data
}

export async function stageAttachments(files: Attachment[], directory: string) {
  const paths: string[] = []
  for (const [index, file] of files.entries()) {
    const name = file.name.trimEnd().replace(/\.+$/, '').slice(-210)
    const path = join(directory, 'attachment-' + (index + 1) + '-' + name)
    await writeFile(path, file.base64, { flag: 'wx', encoding: 'base64' })
    paths.push(path)
  }
  return paths
}
