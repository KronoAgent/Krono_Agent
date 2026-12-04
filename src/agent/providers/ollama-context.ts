import { randomUUID } from 'node:crypto'
import { Readable } from 'node:stream'
import type { ReadableStream } from 'node:stream/web'
import { z } from 'zod'
import { LocalContextOverflow } from './compatible'
import type { CompletionChunk, CompletionRequest, ToolCall } from '../types'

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
    const response = await fetch(origin + '/api/chat', {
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
      throw overflow || new Error(`Ollama could not continue with a larger context (HTTP ${response.status}).`)
    }
    if (!response.body) throw new Error('Ollama returned an empty response.')

    const input = Readable.fromWeb(response.body as ReadableStream<Uint8Array>)
    const calls: ToolCall[] = []
    let thinking = ''
    try {
      for await (const line of readLines(input)) {
        if (!line.trim()) continue
        const data = frame.parse(JSON.parse(line))
        if (data.error) throw new Error('Ollama failed during generation with a larger context.')
        if (data.message?.thinking) {
          thinking += data.message.thinking
          yield { type: 'reasoning', content: data.message.thinking }
        }
        if (data.message?.content) yield { type: 'text', content: data.message.content }
        for (const call of data.message?.tool_calls ?? []) {
          const { name, arguments: args } = call.function
          calls.push({ id: randomUUID(), name, arguments: args })
        }
        if (!data.done) continue
        if (data.done_reason === 'length') throw new Error('Ollama reached its token limit before finishing.')
        if (thinking) yield { type: 'provider_state', providerState: { ollamaThinking: thinking } }
        for (const toolCall of calls) yield { type: 'tool_call', toolCall }
        yield { type: 'done' }
        return
      }
      throw new Error('Ollama disconnected before finishing its response.')
    } finally {
      input.destroy()
    }
  } catch (error) {
    if (request.signal?.aborted) throw new Error('Run cancelled')
    if (timeout.aborted) throw new Error('Ollama timed out while generating with a larger context.')
    if (error instanceof SyntaxError || error instanceof z.ZodError || error instanceof TypeError)
      throw new Error('Krono could not read the response from Ollama while using a larger context.')
    throw error
  }
}
