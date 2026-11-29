import { execFile } from 'node:child_process'
import { randomUUID } from 'node:crypto'
import { readFile } from 'node:fs/promises'
import { join } from 'node:path'
import { promisify } from 'node:util'
import { z } from 'zod'
import type { ToolDefinition } from '../types'

const capture = `
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$bounds = [Windows.Forms.Screen]::PrimaryScreen.Bounds
$bitmap = [Drawing.Bitmap]::new($bounds.Width, $bounds.Height)
try {
  $graphics = [Drawing.Graphics]::FromImage($bitmap)
  try { $graphics.CopyFromScreen($bounds.Location, [Drawing.Point]::Empty, $bounds.Size) }
  finally { $graphics.Dispose() }
  $bitmap.Save($env:KRONO_SCREEN_CAPTURE_FILE, [Drawing.Imaging.ImageFormat]::Png)
} finally { $bitmap.Dispose() }
`

export const screenshotTool: ToolDefinition = {
  name: 'capture_screenshot',
  description: 'Capture the Windows primary display and save it as a PNG in this run’s temporary files.',
  inputSchema: z.object({}).strict(),
  capabilities: { requiresPermission: 'desktop', canCancel: true, longRunning: false },
  async execute(_, context) {
    if (process.platform !== 'win32' || !context.scratchDir)
      return { success: false, error: 'Screen capture is unavailable for this run.' }
    const path = join(context.scratchDir, 'screenshot-' + randomUUID() + '.png')
    const powershell = join(process.env.SystemRoot ?? 'C:\\Windows', 'System32', 'WindowsPowerShell', 'v1.0', 'powershell.exe')
    try {
      await promisify(execFile)(powershell, ['-NoProfile', '-NonInteractive', '-Command', capture], {
        windowsHide: true,
        signal: context.signal,
        timeout: 15_000,
        env: { ...process.env, KRONO_SCREEN_CAPTURE_FILE: path },
      })
      const image = await readFile(path)
      return { success: true, output: path, imagePng: image.length <= 5_000_000 ? image.toString('base64') : undefined }
    } catch {
      return { success: false, error: 'Could not capture the primary display during this Windows session.' }
    }
  },
}
