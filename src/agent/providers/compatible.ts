import OpenAI from 'openai'
import { randomUUID } from 'node:crypto'
import profiles from './catalog.json'
import type { CompletionChunk, CompletionRequest, ConnectionTestResult, Model, ModelCapabilities, ProviderAdapter, ProviderConfig } from '../types'
import { LocalContextOverflow } from '../context-window'
import { OllamaContext, ollamaFetch } from './ollama-context'

export const COMPATIBLE_PROFILES = profiles
export type CompatibleId = keyof typeof profiles
export function isCompatibleProvider(id: string): id is CompatibleId { return Object.hasOwn(profiles, id) }
export function isLocalProvider(id: string): boolean { return id === 'local' || id === 'ollama' || id === 'lmstudio' }

class CompatibleStreamError extends Error {}

// Keys must never be placed in URLs, redirects, command lines or error messages.
export function compatibleEndpoint(value: string): URL {
  let url: URL
  try { url = new URL(value) } catch { throw new Error('Enter a complete endpoint URL, including /v1.') }
  const loopback = ['localhost', '127.0.0.1', '[::1]'].includes(url.hostname)
  if ((url.protocol !== 'https:' && !(url.protocol === 'http:' && loopback)) || url.username || url.password || url.search || url.hash) {
    throw new Error('Use HTTPS, or HTTP on loopback only. Credentials, query parameters and fragments are not allowed in endpoint URLs.')
  }
  return url
}

export class CompatibleProvider implements ProviderAdapter {
  readonly name: string
  private client: OpenAI | null = null
  private toolsEnabled = false
  private ollamaOrigin?: string
  protected readonly ollamaContext = new OllamaContext()
  constructor(public readonly id: CompatibleId) { this.name = profiles[id].name }

  async configure(config: ProviderConfig): Promise<void> {
    const url = compatibleEndpoint(config.endpoint || profiles[this.id].endpoint)
    const key = config.apiKey?.trim()
    this.ollamaOrigin = this.id === 'ollama' && !key && url.pathname.replace(/\/$/, '') === '/v1' ? url.origin : undefined
    if (!key && (profiles[this.id].requiresKey || !['localhost', '127.0.0.1', '[::1]'].includes(url.hostname))) throw new Error('This provider or remote endpoint requires an API key.')
    this.toolsEnabled = config.toolsEnabled === true
    this.client = new OpenAI({ apiKey: key || 'local', baseURL: url.href.replace(/\/$/, ''), maxRetries: 0, timeout: 120_000,
      ...(this.id === 'ollama' ? { fetch: ollamaFetch } : {}),
      // Refuse redirects so credentials cannot follow an endpoint to another host.
      fetchOptions: { redirect: 'error' }, dangerouslyAllowBrowser: false })
  }

  async testConnection(): Promise<ConnectionTestResult> {
    try { const start = Date.now(); await this.listModels(); return { success: true, latencyMs: Date.now() - start } }
    catch (error) { return { success: false, diagnostic: describeFailure(error, 'test') } }
  }

  async listModels(): Promise<Model[]> {
    if (!this.client) throw new Error('Provider not configured')
    try { const result = await this.client.models.list({ timeout: 15_000 }); return result.data.map(model => ({ id: model.id, name: model.id, providerId: this.id, createdAt: model.created > 0 ? model.created * 1000 : undefined, capabilities: this.getModelCapabilities(model.id) })) }
    catch (error) { throw new Error('Could not discover models. Check the server and credentials, or enter a model ID manually.', { cause: error }) }
  }

  getModelCapabilities(_modelId: string): ModelCapabilities {
    return { supportsTools: this.toolsEnabled, supportsImages: false, supportsReasoningEffort: false, supportsStructuredOutput: false, contextWindow: 0, maxOutputTokens: 0, streamingSupported: true }
  }

  async *createCompletion(request: CompletionRequest): AsyncIterable<CompletionChunk> {
    if (this.ollamaOrigin) {
      yield* this.ollamaContext.complete(this.ollamaOrigin, request, () => this.completeCompatible(request))
      return
    }
    yield* this.completeCompatible(request)
  }

  private async *completeCompatible(request: CompletionRequest): AsyncIterable<CompletionChunk> {
    if (!this.client) throw new Error('Provider not configured')
    if (request.tools?.length && !this.toolsEnabled) throw new Error('Tool calling is disabled for this endpoint/model.')
    const messages: OpenAI.Chat.Completions.ChatCompletionMessageParam[] = request.messages.map(message => {
      if (message.role === 'tool') return { role: 'tool', content: message.content, tool_call_id: message.toolCallId! }
      if (message.toolCalls?.length) return { role: 'assistant', content: message.content || null, tool_calls: message.toolCalls.map(call => ({ id: call.id, type: 'function', function: { name: call.name, arguments: JSON.stringify(call.arguments) } })) }
      return { role: message.role, content: message.content }
    })
    const calls = new Map<number, { id: string; activityId: string; name: string; arguments: string }>()
    const local = isLocalProvider(this.id)
    try {
      const stream = await this.client.chat.completions.create({ model: request.model, messages, stream: true,
        ...(request.tools?.length ? { tools: request.tools.map(tool => ({ type: 'function' as const, function: { name: tool.name, description: tool.description, parameters: tool.inputSchema } })) } : {}),
        ...(request.requiredTool && (this.id === 'ollama' || this.id === 'local')
          ? { tool_choice: { type: 'function' as const, function: { name: request.requiredTool } } } : {}),
        ...(request.maxTokens ? { max_tokens: request.maxTokens } : {}),
      }, { signal: request.signal, timeout: 30 * 60 * 1000 })
      let finished = false
      let thinking = ''
      const announced = new Set<number>()
      for await (const chunk of stream) {
        const choice = chunk.choices?.[0]
        if (!choice) continue
        const delta = (choice.delta ?? {}) as Partial<typeof choice.delta> & { reasoning_content?: unknown; reasoning?: unknown }
        const reasoning = delta.reasoning_content ?? delta.reasoning
        if (typeof reasoning === 'string' && reasoning) {
          if (this.id === 'local' || this.id === 'ollama') thinking += reasoning
          yield { type: 'reasoning', content: reasoning }
        }
        if (delta.content) yield { type: 'text', content: delta.content }
        for (const fragment of delta.tool_calls || []) {
          const call = calls.get(fragment.index) || { id: '', activityId: fragment.id || randomUUID(), name: '', arguments: '' }
          if (fragment.id) call.id = fragment.id
          call.name += fragment.function?.name || ''; call.arguments += fragment.function?.arguments || ''; calls.set(fragment.index, call)
          if (!announced.has(fragment.index)) {
            announced.add(fragment.index)
            yield { type: 'tool_call_start', toolStart: { id: call.activityId, name: call.name || 'Tool call' } }
          }
        }
        if (choice.finish_reason) {
          if (choice.finish_reason === 'length' && local)
            throw new CompatibleStreamError('The local model hit its token limit before finishing. Start a shorter chat or increase the context limit in the model server.')
          if (choice.finish_reason === 'length') throw new CompatibleStreamError('The model reached its output token limit.')
          if (!['stop', 'tool_calls'].includes(choice.finish_reason)) {
            if (local) throw new CompatibleStreamError('The local model ended the response with an unsupported completion status.')
            throw new Error('Incomplete response')
          }
          finished = true
        }
      }
      if (!finished) throw new CompatibleStreamError(local
        ? 'The local model disconnected before finishing. Check that its server is still running, then retry.'
        : 'The endpoint returned an incomplete response and disconnected.')
      if (thinking && calls.size) yield { type: 'provider_state', providerState: { ollamaThinking: thinking } }
      for (const call of calls.values()) {
        let args: unknown
        try { args = JSON.parse(call.arguments || '{}') } catch { args = null }
        if (!call.id || !call.name || !args || typeof args !== 'object' || Array.isArray(args))
          throw new CompatibleStreamError('The local model sent an incomplete tool call. Retry the task or choose a model with stronger tool support.')
        yield { type: 'tool_call', toolCall: { id: call.id, ...(call.activityId !== call.id ? { activityId: call.activityId } : {}),
          name: call.name, arguments: args as Record<string, unknown>, rawArguments: call.arguments || '{}' } }
      }
      yield { type: 'done' }
    } catch (error) {
      if (request.signal?.aborted) throw new Error('Run cancelled')
      if (error instanceof CompatibleStreamError) throw error
      if (local && error instanceof OpenAI.APIConnectionTimeoutError)
        throw new Error('The local model server timed out. Check whether the model is still loading or busy.')
      if (local && error instanceof OpenAI.APIConnectionError && !error.status)
        throw new Error('Could not connect to the local model server. Start the server and verify the endpoint in Settings.')
      if (error instanceof OpenAI.APIError) {
        if (local && error.status === 404)
          throw new Error('The local model or API endpoint was not found. Check the model name and server URL in Settings.')
        if (local && error.status === 400) {
          const overflow = LocalContextOverflow.from(error.message)
          if (overflow) throw overflow
          if (/does not support tools|tool calling is not supported/i.test(error.message))
            throw new Error('The local model does not support tools. Switch to Chat mode or select a model with tool support.')
          if (/context.length|context window|too many tokens|input length.*(?:exceeds|limit)/i.test(error.message))
            throw new Error('The request exceeds the local model’s context limit. Start a shorter chat or increase the server’s context limit.')
        }
        if (error.status === 401 || error.status === 403) throw new Error('Provider authentication or model access denied. Check the key and model permissions.')
        if (error.status === 400 && /context.length|context window|too many tokens|input length.*(?:exceeds|limit)/i.test(error.message))
          throw new Error('The request exceeded the model context window.')
        if (error.status === 429) {
          const retry = error.headers?.get('retry-after') || ''
          const seconds = /^\d+$/.test(retry) ? Number(retry) : (Date.parse(retry) - Date.now()) / 1000
          throw new Error('Provider rate limit or quota reached.' + (Number.isFinite(seconds) && seconds > 0 ? ` Retry in ${Math.min(86400, Math.ceil(seconds))} seconds.` : ' Check your provider quota before retrying.'))
        }
        if (local && error.status && error.status >= 500)
          throw new Error(`The local model server failed during generation (HTTP ${error.status}).`, { cause: error })
        if (local && error.status)
          throw new Error(`The local model server rejected the generation request (HTTP ${error.status}).`, { cause: error })
        if (error.status && error.status >= 500) throw new Error('Provider is temporarily unavailable. Try again later.', { cause: error })
      }
      if (local) throw new Error('The local model server returned a response that Krono could not decode.')
      throw new Error('Endpoint response failed or was incomplete. Check the server, model ID, model capabilities and credentials.', { cause: error })
    }
  }

  async cancelCompletion(_requestId: string): Promise<void> { /* Requests use AbortSignal. */ }
}
import { describeFailure } from '../diagnostics'
