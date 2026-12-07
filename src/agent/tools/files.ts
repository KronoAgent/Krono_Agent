import { open, readFile, writeFile, readdir, stat, realpath } from 'fs/promises'
import { join, resolve, relative, isAbsolute, dirname, basename } from 'path'
import type { ToolDefinition, ExecutionContext, ToolResult } from '../types'
import { z } from 'zod'

export async function authorizePath(target: string, context: ExecutionContext, writing = false) {
  if (context.permissions !== 'project') return
  let canonical: string
  try { canonical = await realpath(target) }
  catch (error) {
    if (!writing || (error as NodeJS.ErrnoException).code !== 'ENOENT') throw error
    canonical = join(await realpath(dirname(target)), basename(target))
  }
  const roots = context.scratchDir ? [context.scratchDir, ...context.projectDirs] : context.projectDirs
  for (const root of roots) {
    let canonicalRoot: string
    try { canonicalRoot = await realpath(root) }
    catch { continue }
    const rel = relative(canonicalRoot, canonical)
    if (rel === '' || (!isAbsolute(rel) && rel !== '..' && !rel.startsWith('..' + requireSeparator()))) return
  }
  throw new Error('Path is outside project directories')
}
function requireSeparator() { return process.platform === 'win32' ? String.fromCharCode(92) : '/' }

const ReadFileSchema = z.object({
  path: z.string(),
})

const WriteFileSchema = z.object({
  path: z.string().describe('A file path, relative to the default project folder or absolute.'),
  content: z.string().describe('The complete text to save in the file. Use an empty string to write an empty file.'),
})

const previewLimit = 24_000
async function filePreview(path: string) {
  try {
    const file = await open(path, 'r')
    try {
      const buffer = Buffer.alloc(previewLimit)
      const { bytesRead } = await file.read(buffer, 0, buffer.length, 0)
      return buffer.subarray(0, bytesRead).toString('utf8')
    } finally { await file.close() }
  } catch { return '' }
}

const ListFilesSchema = z.object({
  path: z.string(),
  recursive: z.boolean().optional(),
})

export const readFileTool: ToolDefinition = {
  name: 'read_file',
  description: 'Read the contents of a text file',
  inputSchema: ReadFileSchema,
  capabilities: {
    requiresPermission: 'read',
    canCancel: false,
    longRunning: false,
  },

  async execute(input: unknown, context: ExecutionContext): Promise<ToolResult> {
    try {
      const { path } = ReadFileSchema.parse(input)
      const absolutePath = resolve(context.projectDirs[0] ?? process.cwd(), path)

      await authorizePath(absolutePath, context, false)

      const content = await readFile(absolutePath, 'utf-8')

      return {
        success: true,
        output: content,
      }
    } catch (error) {
      return {
        success: false,
        error: error instanceof Error ? error.message : 'Failed to read file',
      }
    }
  },
}

export const writeFileTool: ToolDefinition = {
  name: 'write_file',
  description: 'Create or replace a local file with the supplied complete contents. Call this to apply changes requested by the user.',
  inputSchema: WriteFileSchema,
  capabilities: {
    requiresPermission: 'write',
    canCancel: false,
    longRunning: false,
  },

  async execute(input: unknown, context: ExecutionContext): Promise<ToolResult> {
    try {
      const { path, content } = WriteFileSchema.parse(input)
      const absolutePath = resolve(context.projectDirs[0] ?? process.cwd(), path)

      await authorizePath(absolutePath, context, true)

      // Request approval for write operation
      if (context.permissions === 'ask') {
        const approval = await context.requestApproval({
          id: `write_${Date.now()}`,
          action: 'write_file',
          target: absolutePath,
          details: { contentLength: content.length },
        })

        if (!approval.approved) {
          return {
            success: false,
            error: 'Write operation denied by user',
          }
        }
      }

      const privateFile = /(^\.env($|\.)|^\.npmrc$|credential|secret|\.(pem|key|pfx)$)/i.test(basename(absolutePath))
      const before = context.emitFileChange && !privateFile ? await filePreview(absolutePath) : ''
      context.signal?.throwIfAborted()
      await writeFile(absolutePath, content, 'utf-8')
      context.emitFileChange?.({ path: absolutePath, before, after: privateFile ? '' : content.slice(0, previewLimit),
        partial: privateFile || before.length >= previewLimit || content.length > previewLimit })

      return {
        success: true,
        output: `File written successfully: ${path}`,
      }
    } catch (error) {
      return {
        success: false,
        error: error instanceof Error ? error.message : 'Failed to write file',
      }
    }
  },
}

export const listFilesTool: ToolDefinition = {
  name: 'list_files',
  description: 'List files and directories in a path',
  inputSchema: ListFilesSchema,
  capabilities: {
    requiresPermission: 'read',
    canCancel: false,
    longRunning: false,
  },

  async execute(input: unknown, context: ExecutionContext): Promise<ToolResult> {
    try {
      const { path, recursive = false } = ListFilesSchema.parse(input)
      const absolutePath = resolve(context.projectDirs[0] ?? process.cwd(), path)

      await authorizePath(absolutePath, context, false)

      const files = await listDirectory(absolutePath, recursive)

      return {
        success: true,
        output: files.join('\n'),
      }
    } catch (error) {
      return {
        success: false,
        error: error instanceof Error ? error.message : 'Failed to list files',
      }
    }
  },
}

async function listDirectory(dirPath: string, recursive: boolean): Promise<string[]> {
  const results: string[] = []
  const entries = await readdir(dirPath, { withFileTypes: true })

  for (const entry of entries) {
    const fullPath = join(dirPath, entry.name)
    const stats = await stat(fullPath)

    if (entry.isDirectory()) {
      results.push(`${fullPath}/ (directory)`)
      if (recursive) {
        const subFiles = await listDirectory(fullPath, true)
        results.push(...subFiles)
      }
    } else {
      results.push(`${fullPath} (${stats.size} bytes)`)
    }
  }

  return results
}

export const FILE_TOOLS = [readFileTool, writeFileTool, listFilesTool]
