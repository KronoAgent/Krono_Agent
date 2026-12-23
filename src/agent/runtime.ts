import { z } from 'zod'
import { isAbsolute } from 'node:path'
import { realpath, stat } from 'node:fs/promises'
import type { ZodTypeAny } from 'zod'
import type { ExecutionContext, ToolCall } from './types'
import type {
  ProviderAdapter,
  ProviderConfig,
  CompletionRequest,
  CompletionChunk,
  ToolDefinition,
  Message,
} from './types'
import { OpenAIProvider } from './providers/openai'
import { isLocalProvider } from './providers/compatible'
import { FILE_TOOLS } from './tools/files'
import { runCommandTool, sensitiveVariable } from './tools/commands'
import { compactContext, isContextOverflow } from './context-window'

interface AgentConfig {
  mode: 'chat' | 'plan' | 'agent' | 'goal'
  permissions: 'ask' | 'project' | 'full'
  modelId: string
  reasoningEffort?: CompletionRequest['reasoningEffort']
  fastMode?: boolean
  providerId: string
  projectPath?: string
  projectDirs?: string[]
  scratchDir?: string
  instructions?: string
  memories?: string[]
  signal?: AbortSignal
  maxToolCalls?: number
  toolsEnabled?: boolean
  requestApproval?: ExecutionContext['requestApproval']
  emitProgress?: ExecutionContext['emitProgress']
  emitFileChange?: ExecutionContext['emitFileChange']
  emitFileTrackingPartial?: ExecutionContext['emitFileTrackingPartial']
  emitToolActivity?: (activity: { id: string; name: string; target?: string; inputJson?: string; succeeded?: boolean }) => void
}

export class AgentRuntime {
  private providers: Map<string, ProviderAdapter> = new Map()
  private tools: Map<string, ToolDefinition> = new Map()
  private providerKeys: Map<string, string> = new Map()

  constructor() {
    // Register default provider
    this.registerProvider(new OpenAIProvider())

    // Register tools
    this.registerTools(FILE_TOOLS)
    this.registerTools([runCommandTool])
  }

  getProvider(id: string): ProviderAdapter | undefined { return this.providers.get(id) }

  registerProvider(provider: ProviderAdapter): void {
    this.providers.set(provider.id, provider)
  }

  registerTools(tools: ToolDefinition[]): void {
    for (const tool of tools) {
      this.tools.set(tool.name, tool)
    }
  }

  async configureProvider(providerId: string, apiKey: string, options: Omit<ProviderConfig, 'apiKey'> = {}): Promise<void> {
    const provider = this.providers.get(providerId)
    if (!provider) {
      throw new Error(`Provider ${providerId} not found`)
    }

    await provider.configure({ ...options, apiKey })
    this.providerKeys.set(providerId, apiKey)
  }

  async *execute(
    messages: Message[],
    config: AgentConfig
  ): AsyncIterable<CompletionChunk> {
    const provider = this.providers.get(config.providerId)
    if (!provider) {
      throw new Error(`Provider ${config.providerId} not found`)
    }

    const projectDirs = new Set<string>()
    for (const folder of config.projectDirs ?? (config.projectPath ? [config.projectPath] : [])) {
      if (!isAbsolute(folder)) continue
      try {
        const path = await realpath(folder)
        if ((await stat(path)).isDirectory()) projectDirs.add(path)
      } catch { /* A deleted, offline or inaccessible folder cannot be used for this run. */ }
    }
    config = { ...config, projectDirs: [...projectDirs] }

    // Get available tools based on mode
    const availableTools = config.toolsEnabled === false ? [] : this.getToolsForMode(config.mode, config.permissions)

    // Build system prompt
    const systemPrompt = config.toolsEnabled === false
      ? this.buildSystemPrompt({ ...config, mode: 'chat' }) + '\nTool calling is disabled for this endpoint/model. Answer using conversation context only; do not claim access to files, terminals or other tools.'
      : this.buildSystemPrompt(config, availableTools)

    // Prepare messages
    const allMessages: Message[] = [
      { role: 'system', content: systemPrompt },
      ...messages,
    ]

    // Create completion request
    const capabilities = provider.getModelCapabilities(config.modelId)
    const efforts = capabilities.reasoningEfforts ?? ['low', 'medium', 'high']
    const request: CompletionRequest = {
      model: config.modelId,
      reasoningEffort: capabilities.supportsReasoningEffort && config.reasoningEffort && efforts.includes(config.reasoningEffort) ? config.reasoningEffort : undefined,
      fastMode: config.fastMode && capabilities.supportsFastMode === true,
      messages: allMessages,
      tools: availableTools.length > 0 ? this.convertToolsForProvider(availableTools) : undefined,
      stream: true,
    }

    const redactValues = [...new Set([this.providerKeys.get(config.providerId), ...Object.entries(process.env)
      .filter(([name]) => sensitiveVariable.test(name)).map(([, value]) => value)]
      .filter((value): value is string => !!value && value.length >= 4))].sort((a, b) => b.length - a.length)
    const redact = (value: string | undefined) => redactValues.reduce((text, secret) => text?.split(secret).join('[redacted]'), value)
    const credentialKey = /^(?:password|passwd|secret|client[_-]?secret|api[_-]?key|(?:access|refresh|auth)[_-]?token|token|authorization|cookie|credentials?)$/i
    const redactArgument = (value: string) => /(?:password|secret|api[_-]?key|token|authorization)\s*[:=]|(?:bearer|basic)\s+\S+|\bsk-(?:proj-)?[\w-]{12,}/i.test(value)
      ? '[redacted]' : redact(value)!
    function activityInput(call: ToolCall): string {
      let changed = false
      const sanitized = JSON.stringify(call.arguments, (key, value: unknown) => {
        const safe = credentialKey.test(key) ? '[redacted]' : typeof value === 'string' ? redactArgument(value) : value
        changed ||= value !== safe
        return safe
      })
      const original = call.rawArguments ?? sanitized
      return changed ? sanitized : redact(original)!
    }
    let calls = 0
    let compactions = 0
    const latestTask = [...messages].reverse().find(message => message.role === 'user')
    const taskText = latestTask?.content ?? ''
    const explicitlyRequestsWrite = (config.providerId === 'ollama' || config.providerId === 'local') &&
      /\bwrite_file\b/i.test(taskText) &&
      /\b(?:use|using|call|invoke|replace|save|overwrite|apply)\b|(?:תכתוב|כתוב|תשתמש|השתמש|תשמור|שמור|תחליף|החלף)/i.test(taskText) &&
      !/\b(?:do not|don't|never|without using)\b[^.!?\n]{0,50}\bwrite_file\b|(?:אל|בלי)\s+(?:תכתוב|תשתמש|לכתוב|להשתמש)/i.test(taskText) &&
      availableTools.some(tool => tool.name === 'write_file')
    let wroteFile = false
    let writeDeclined = false
    let retryWrite = false
    let retriedWrite = false
    let invalidLocalCalls = 0
    const failures = new Map<string, number>()
    const deniedActions = new Set<string>()
    const deadline = Date.now() + 30 * 60 * 1000
    while (true) {
      if (config.signal?.aborted) throw new Error('Run cancelled')
      if (Date.now() > deadline) throw new Error('Run time budget exceeded')
      const pending: ToolCall[] = []
      const announced = new Map<string, string>()
      let text = ''
      let prefix = ''
      let lineStart = true
      let markedFinal = false
      let skipMarkerNewline = false
      const finalMarkers = ['[[final]]', 'final answer:', 'final response:', '**final answer:**', '**final response:**', 'תשובה סופית:']
      let providerState: Record<string, unknown> | undefined
      if (config.mode !== 'chat') yield { type: 'thinking' }
      try {
        const callRequest = retryWrite
          ? { ...request, tools: request.tools?.filter(tool => tool.name === 'write_file'), requiredTool: 'write_file' }
          : request
        retryWrite = false
        for await (const chunk of provider.createCompletion({ ...callRequest, signal: config.signal })) {
          if (config.signal?.aborted) throw new Error('Run cancelled')
          if (chunk.type === 'error') throw chunk.error || new Error('Provider request failed')
          if (chunk.type === 'provider_state') { providerState = chunk.providerState; continue }
          if (chunk.type === 'reasoning') { yield { ...chunk, content: redact(chunk.content) }; continue }
          if (chunk.type === 'text') {
            let content = prefix + (chunk.content ?? '')
            prefix = ''
            while (content) {
              if (skipMarkerNewline) {
                content = content.replace(/^\r?\n/, '')
                skipMarkerNewline = false
              }
              if (!content) break
              const canMark = config.mode !== 'chat' && chunk.textPhase !== 'commentary' && !markedFinal && lineStart
              const markerLine = canMark ? content.replace(/^[ \t]+/, '') : ''
              const markerText = markerLine.toLowerCase()
              if (canMark && finalMarkers.some(marker => marker.startsWith(markerText) && marker !== markerText)) {
                prefix = content
                break
              }
              const marker = canMark ? finalMarkers.find(marker =>
                markerText.startsWith(marker) && /^(?:\s|$)/.test(markerText.slice(marker.length))) : undefined
              if (marker) {
                content = markerLine.slice(marker.length).replace(/^[ \t]+/, '')
                markedFinal = true
                skipMarkerNewline = true
                if (content === '\r') content = ''
                continue
              }
              const end = content.indexOf('\n') + 1
              const part = end ? content.slice(0, end) : content
              content = end ? content.slice(end) : ''
              lineStart = end > 0
              text += part
              const textPhase = chunk.textPhase ?? (markedFinal || config.mode === 'chat' ? 'final' : undefined)
              if (textPhase !== 'final' || !explicitlyRequestsWrite || wroteFile)
                yield { ...chunk, content: part, textPhase }
            }
            continue
          }
          if (prefix) {
            yield { type: 'text', content: prefix }
            prefix = ''
          }
          if (chunk.type === 'tool_call_start' && chunk.toolStart) {
            if (!announced.has(chunk.toolStart.id)) {
              announced.set(chunk.toolStart.id, chunk.toolStart.name)
              config.emitToolActivity?.(chunk.toolStart)
            }
            continue
          }
          if (chunk.type === 'tool_call' && chunk.toolCall) {
            const call = chunk.toolCall
            announced.delete(call.activityId ?? call.id)
            const target = call.arguments.command ?? call.arguments.path ?? call.arguments.query ?? call.arguments.url
            config.emitToolActivity?.({ id: call.activityId ?? call.id, name: call.name, inputJson: activityInput(call),
              target: typeof target === 'string' ? redactArgument(target).slice(0, 4000) : undefined })
            pending.push(call)
          } else if (chunk.type !== 'done') yield chunk
        }
      } catch (error) {
        if (config.signal?.aborted) throw new Error('Run cancelled')
        if (!isContextOverflow(error) || compactions >= 3) throw error
        for (const [id, name] of announced) config.emitToolActivity?.({ id, name, succeeded: false })
        for (const call of pending) config.emitToolActivity?.({ id: call.activityId ?? call.id, name: call.name, succeeded: false })
        await compactContext(provider, { ...request, signal: config.signal }, latestTask, error, compactions++, text)
        continue
      }
      if (prefix) yield { type: 'text', content: prefix }
      if (config.signal?.aborted) throw new Error('Run cancelled')
      if (announced.size) throw new Error('Model did not finish sending a tool call')
      if (!pending.length) {
        if (explicitlyRequestsWrite && !wroteFile) {
          if (!retriedWrite && !writeDeclined) {
            retryWrite = retriedWrite = true
            request.messages.push({ role: 'user', content: 'The requested write was not executed. Use the write_file tool now with the requested path and complete content. Do not report success until the tool returns success.' })
            continue
          }
          yield { type: 'text', textPhase: 'final', content: writeDeclined
            ? 'No file was saved. The write was declined.' : 'No file was saved. The requested write did not complete successfully.' }
        }
        yield { type: 'done' }; return
      }
      request.messages.push({ role: 'assistant', content: text, toolCalls: pending, providerState })
      for (const call of pending) {
        if (++calls > (config.maxToolCalls ?? 100)) throw new Error('Tool-call budget exceeded')
        if (config.signal?.aborted) throw new Error('Run cancelled')
        const tool = availableTools.find(candidate => candidate.name === call.name)
        if (!tool) {
          config.emitToolActivity?.({ id: call.activityId ?? call.id, name: call.name, succeeded: false })
          throw new Error('Model requested a tool unavailable in the current mode')
        }
        const validation = (tool.inputSchema as ZodTypeAny).safeParse(call.arguments)
        if (!validation.success) {
          config.emitToolActivity?.({ id: call.activityId ?? call.id, name: call.name, succeeded: false })
          if (!isLocalProvider(config.providerId)) throw validation.error
          const explanation = `The local model sent invalid parameters for ${tool.name}.`
          if (++invalidLocalCalls >= 3) throw new Error(explanation + ' Try a shorter task or select a model with stronger tool support.')
          request.messages.push({ role: 'tool', toolCallId: call.id, content: JSON.stringify({
            success: false, error: explanation + ' Retry using the parameter types in the tool definition.',
          }) })
          continue
        }
        const parsed = validation.data
        const context: ExecutionContext = {
          projectDirs: [...projectDirs],
          scratchDir: config.scratchDir,
          permissions: config.permissions,
          signal: config.signal,
          redactValues,
          requestApproval: config.requestApproval ?? (async () => ({ approved: false })),
          emitProgress: progress => config.emitProgress?.({ ...progress, message: redact(progress.message)! }),
          emitFileChange: config.emitFileChange ? change => config.emitFileChange?.({ ...change,
            path: redact(change.path)!, before: redact(change.before)!, after: redact(change.after)! }) : undefined,
          emitFileTrackingPartial: config.emitFileTrackingPartial,
        }
        const permission = tool.capabilities.requiresPermission
        const step = call.name + JSON.stringify(call.arguments)
        if (permission !== 'none' && permission !== 'read' && config.permissions === 'ask') {
          const details = parsed && typeof parsed === 'object' && !Array.isArray(parsed) ? parsed as Record<string, unknown> : call.arguments
          const approved = !deniedActions.has(step) && (await context.requestApproval({ id: call.id, action: call.name, target: String(details.command ?? details.path ?? details.url ?? details.link ?? details.repository ?? details.projectId ?? (call.name === 'capture_screenshot' ? 'Primary display' : '')), details })).approved
          if (config.signal?.aborted) throw new Error('Run cancelled')
          if (!approved) {
            if (call.name === 'write_file') writeDeclined = true
            config.emitToolActivity?.({ id: call.activityId ?? call.id, name: call.name, succeeded: false })
            deniedActions.add(step)
            request.messages.push({ role: 'tool', toolCallId: call.id, content: JSON.stringify({
              success: false, error: 'The user declined approval for this action. Continue with allowed work or explain what remains.',
            }) })
            continue
          }
          // Approval is bound to this one action, not future calls.
          context.requestApproval = async () => ({ approved: true })
        }
        yield { type: 'tool_call', toolCall: call }
        const { imagePng, ...raw } = await tool.execute(parsed, context).catch(error => {
          config.emitToolActivity?.({ id: call.activityId ?? call.id, name: call.name, succeeded: false })
          throw error
        })
        config.emitToolActivity?.({ id: call.activityId ?? call.id, name: call.name, succeeded: raw.success })
        if (call.name === 'write_file' && raw.success) wroteFile = true
        const result = { ...raw, output: redact(raw.output), error: redact(raw.error), artifacts: raw.artifacts?.map(artifact => ({ ...artifact, name: redact(artifact.name)!, content: redact(artifact.content)! })) }
        if (!result.success) {
          const count = (failures.get(step) ?? 0) + 1; failures.set(step, count)
          if (count >= 3) throw new Error('Stopped after three failures of the same tool action')
        } else failures.delete(step)
        request.messages.push({ role: 'tool', content: JSON.stringify(result), toolCallId: call.id, imagePng: config.providerId === 'openai' ? imagePng : undefined })
      }
    }
  }

  private buildSystemPrompt(config: AgentConfig, tools: ToolDefinition[] = []): string {
    let prompt = 'You are Krono Agent, a helpful AI assistant. Use fenced Markdown blocks for code. When a note, tip, or warning needs emphasis, use a Markdown callout: place > [!NOTE], > [!TIP], or > [!WARNING] on its own line and prefix the body lines with >.'

    switch (config.mode) {
      case 'chat':
        prompt += ' You can answer questions but cannot use any tools or perform actions.'
        break
      case 'plan':
        prompt +=
          ' Plan mode lets you read files and analyze code. Use the available read tools to inspect the project. If the user requests implementation, explain that applying changes requires switching the conversation to Agent mode.'
        break
      case 'agent':
        prompt +=
          ' Use the tools supplied for this run to carry out the user task within the authorized permission scope.'
        break
      case 'goal':
        prompt +=
          ' You are working on a multi-step goal in this run. Break down complex tasks and track progress.'
        break
    }

    if (config.mode !== 'chat') switch (config.permissions) {
      case 'ask':
        prompt += ' Call the supplied tools when needed. The app presents the approval prompt for writes, commands and desktop actions when you call the tool. Use read-only tools directly within the authorized scope. Report actual tool errors if access fails.'
        break
      case 'project':
        prompt += ' You have permission to work within the configured project folders.'
        prompt += ' File tools enforce the boundaries of these folders. Shell commands and desktop tools are unavailable with Project permissions.'
        break
      case 'full':
        prompt += ' Your permission ceiling permits access beyond project directories. Use only the tools explicitly supplied for this run.'
        break
    }

    if (config.projectDirs?.length) {
      prompt += '\nProject folders on this device (absolute paths, first is the default):\n' + config.projectDirs.join('\n')
      if (tools.some(tool => tool.name === 'read_file')) {
        prompt += '\nThese folders are on the user’s local file system. Call read_file to read their source files directly. If the file name is unknown, call list_files with path "." to find it. Use relative paths for the default folder and absolute paths for the others.'
        prompt += ' Before saying you cannot access a project file or asking the user to paste its contents, try the appropriate file tool and report the actual error if it fails.'
      }
    } else if (config.mode !== 'chat') {
      prompt += '\nNo configured project folder is available on this device. If the task requires the project files, ask the user to attach a source folder to the project.'
    }
    if (tools.some(tool => tool.name === 'write_file')) {
      prompt += '\nWhen the user asks you to apply changes, call write_file for each relevant file with its complete updated contents. Code and diffs in the chat do not change files. Do not finish an implementation request after only reading or proposing changes: write them, check the tool result, and report what was actually saved or what prevented the write. For a new file or an explicit complete replacement, call write_file directly. The app handles permissions and approvals.'
    }
    if (['agent','goal'].includes(config.mode) && config.permissions !== 'project') prompt += '\nExecution environment: ' + process.platform + '. Command shell: ' + (process.platform === 'win32' ? 'Windows PowerShell' : '/bin/sh') + '.'
    if (config.instructions) prompt += '\nUser project instructions:\n' + config.instructions
    if (config.memories?.length) prompt += '\nUser-saved memories:\n' + config.memories.join('\n')
    if (config.mode === 'agent' || config.mode === 'goal')
      prompt += '\nGive short progress updates before the relevant tool calls. When the work is complete, give the user your final answer directly. Omit repeated progress updates, draft answers, self-instructions, and lead-ins about how you plan to respond.'
    if (config.mode !== 'chat')
      prompt += '\nStart your final text turn with [[FINAL]] on its own line, followed by the answer. Use this marker only when you are done with tools and ready to address the user.'
    if (config.mode === 'chat') prompt += '\nChat mode deliberately provides no tools. Permission selections do not enable actions in this mode. Answer from the supplied conversation context only; do not request tool execution or claim to inspect files, browse, run commands or control the computer.'
    return prompt
  }

  private getToolsForMode(
    mode: AgentConfig['mode'],
    permissions: AgentConfig['permissions']
  ): ToolDefinition[] {
    switch (mode) {
      case 'chat':
        // No tools in chat mode
        return []

      case 'plan':
        // Read-only tools
        return Array.from(this.tools.values()).filter(
          (tool) =>
            tool.name === 'read_file' ||
            tool.name === 'list_files'
        )

      case 'agent':
      case 'goal':
        // All tools available
        return Array.from(this.tools.values()).filter(tool => permissions !== 'project' || !['execute', 'desktop'].includes(tool.capabilities.requiresPermission))

      default:
        return []
    }
  }

  private convertToolsForProvider(tools: ToolDefinition[]): Array<{
    name: string
    description: string
    inputSchema: Record<string, unknown>
  }> {
    return tools.map((tool) => ({
      name: tool.name,
      description: tool.description,
      inputSchema: z.toJSONSchema(tool.inputSchema as ZodTypeAny, { target: 'draft-7' })
    }))
  }
}

// Singleton instance
export const agentRuntime = new AgentRuntime()
