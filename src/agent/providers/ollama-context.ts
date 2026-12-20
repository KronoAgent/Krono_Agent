import { randomUUID } from 'node:crypto'
import { Readable } from 'node:stream'
import type { ReadableStream } from 'node:stream/web'
import { z } from 'zod'
import { Agent } from 'undici'
import { LocalContextOverflow } from '../context-window'
import type { CompletionChunk, CompletionRequest, Message, ToolCall } from '../types'

// Runs already carry a deadline and a cancellation signal. Ollama may spend
// several minutes processing the prompt without sending an intermediate frame.
const ollamaDispatcher = new Agent().compose(dispatch => (options, handler) =>
  dispatch({ ...options, bodyTimeout: 0, headersTimeout: 0 }, handler))
export const ollamaFetch: typeof fetch = (input, init) => {
  const options = { ...init, dispatcher: ollamaDispatcher }
  return fetch(input, options)
}

export class OllamaContext {
  private readonly runs = new WeakMap<Message[], { size: number; limit: number }>()

  async *complete(origin: string, request: CompletionRequest, original: () => AsyncIterable<CompletionChunk>): AsyncIterable<CompletionChunk> {
    let context = this.runs.get(request.messages)
    let overflow: LocalContextOverflow | undefined
    if (!context) {
      try { yield* original(); return }
      catch (error) {
        if (!(error instanceof LocalContextOverflow)) throw error
        overflow = error
        const size = error.available
        context = { size, limit: size * (size < 8192 ? 4 : 2) }
      }
    }
    let { size } = context
    while (true) {
      if (overflow) {
        if (overflow.required >= context.limit) {
          this.runs.set(request.messages, { size: context.limit, limit: context.limit })
          throw overflow
        }
        const nextSize = Math.min(context.limit, Math.ceil((overflow.required + 1024) / 4096) * 4096)
        if (!Number.isSafeInteger(nextSize) || nextSize <= Math.max(size, overflow.available)) throw overflow
        size = nextSize
      }
      this.runs.set(request.messages, { size, limit: context.limit })
      try { yield* completeWithOllamaContext(origin, request, size); return }
      catch (error) {
        if (!(error instanceof LocalContextOverflow)) throw error
        overflow = error
      }
    }
  }
}

const frame = z.object({
  error: z.string().optional(),
  done: z.boolean().optional(),
  done_reason: z.string().optional(),
  message: z.object({
    content: z.string().optional(),
    thinking: z.string().optional(),
    tool_calls: z.array(z.object({
      function: z.object({ name: z.string().min(1), arguments: z.record(z.string(), z.unknown()) }),
    })).optional(),
  }).optional(),
})

async function* readLines(input: Readable): AsyncIterable<string> {
  let remainder = ''
  for await (const chunk of input.setEncoding('utf8')) {
    const lines = (remainder + chunk).split('\n')
    remainder = lines.pop()!
    yield* lines
  }
  if (remainder) yield remainder
}

export async function* completeWithOllamaContext(origin: string, request: CompletionRequest, context: number): AsyncIterable<CompletionChunk> {
  const toolNames = new Map<string, string>()
  const messages = request.messages.map(message => {
    const toolCalls = message.toolCalls?.map(call => {
      toolNames.set(call.id, call.name)
      return { function: { name: call.name, arguments: call.arguments } }
    })
    const thinking = message.providerState?.ollamaThinking
    return {
      role: message.role,
      content: message.content,
      ...(typeof thinking === 'string' && thinking ? { thinking } : {}),
      ...(toolCalls?.length ? { tool_calls: toolCalls } : {}),
      ...(message.toolCallId ? { tool_name: toolNames.get(message.toolCallId) } : {}),
    }
  })
  const timeout = AbortSignal.timeout(30 * 60 * 1000)
  const signal = request.signal ? AbortSignal.any([request.signal, timeout]) : timeout
  try {
    const response = await ollamaFetch(origin + '/api/chat', {
      method: 'POST', redirect: 'error', signal, headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        model: request.model, messages, stream: true,
        options: { num_ctx: context, num_predict: request.maxTokens, temperature: request.temperature },
        tools: request.tools?.map(tool => ({
          type: 'function', function: { name: tool.name, description: tool.description, parameters: tool.inputSchema },
        })),
      }),
    })
    if (!response.ok) {
      const body = await response.text()
      const overflow = response.status === 400 && LocalContextOverflow.from(body)
      let detail = body
      try { const data = JSON.parse(body); if (typeof data.error === 'string') detail = data.error } catch { /* Plain-text error response. */ }
      throw overflow || new Error(`Ollama could not continue with a larger context (HTTP ${response.status}).`, { cause: new Error(detail) })
    }
    if (!response.body) throw new Error('Ollama returned an empty response.')

    const input = Readable.fromWeb(response.body as ReadableStream<Uint8Array>)
    let thinking = ''
    try {
      for await (const line of readLines(input)) {
        if (!line.trim()) continue
        const data = frame.parse(JSON.parse(line))
        if (data.error) {
          const overflow = LocalContextOverflow.from(data.error)
          if (overflow) throw overflow
          if (/out of memory|not enough memory|failed to allocate/i.test(data.error))
            throw new Error('Ollama ran out of memory while using a larger context.')
          if (/runner.*(?:terminated|exited|crashed)|unexpected EOF/i.test(data.error))
            throw new Error('Ollama’s model process stopped before finishing.')
          throw new Error('Ollama failed during generation with a larger context.', { cause: new Error(data.error) })
        }
        if (data.message?.thinking) {
          thinking += data.message.thinking
          yield { type: 'reasoning', content: data.message.thinking }
        }
        if (data.message?.content) yield { type: 'text', content: data.message.content }
        for (const call of data.message?.tool_calls ?? []) {
          const { name, arguments: args } = call.function
          const toolCall: ToolCall = { id: randomUUID(), name, arguments: args }
          yield { type: 'tool_call', toolCall }
        }
        if (!data.done) continue
        if (data.done_reason === 'length') throw new Error('Ollama reached its token limit before finishing.')
        if (thinking) yield { type: 'provider_state', providerState: { ollamaThinking: thinking } }
        yield { type: 'done' }
        return
      }
      throw new Error('Ollama closed the response without sending its completion marker.')
    } finally {
      input.destroy()
    }
  } catch (error) {
    if (request.signal?.aborted) throw new Error('Run cancelled')
    if (timeout.aborted) throw new Error('Ollama timed out while generating with a larger context.')
    if (error instanceof TypeError) {
      const code = (error.cause as { code?: unknown } | undefined)?.code
      const cause = typeof code === 'string' && /^(?:UND_ERR_[A-Z_]+|ECONNRESET|ETIMEDOUT|EPIPE)$/.test(code)
        ? new Error('Connection error: ' + code) : undefined
      throw new Error(error.message === 'fetch failed' ? 'Could not connect to Ollama while using a larger context.' :
        'The connection to Ollama was interrupted while reading the response.', { cause })
    }
    if (error instanceof SyntaxError || error instanceof z.ZodError)
      throw new Error('Krono could not read the response from Ollama while using a larger context.')
    throw error
  }
}
