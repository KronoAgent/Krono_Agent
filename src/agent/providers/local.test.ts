import { afterEach, expect, it, vi } from 'vitest'
import { LocalProvider } from './local'
import { CompatibleProvider } from './compatible'
import { describeFailure } from '../diagnostics'
import type { CompletionChunk, Message } from '../types'

afterEach(() => vi.unstubAllGlobals())

it('discovers only the local catalog and preserves the source of duplicate model IDs', async () => {
  const request = vi.fn(async (input: string) => {
    const url = new URL(input)
    if (url.port === '11434') return Response.json({ models: [
      { name: 'qwen:4b' }, { name: 'qwen:4b' }, { name: 'qwen:cloud' }, { name: 'cloud-alias', remote_host: 'https://ollama.com' },
    ] })
    if (url.port === '1234') return Response.json({ data: [{ id: 'qwen:4b', type: 'llm' }, { id: 'embed', type: 'embeddings' }] })
    throw new TypeError('Server unavailable')
  })
  vi.stubGlobal('fetch', request)
  const provider = new LocalProvider()
  await provider.configure({ endpoint: 'https://example.com/v1', apiKey: 'fixture', toolsEnabled: true })
  expect((await provider.listModels()).map(model => [model.id, model.capabilities.supportsTools])).toEqual([
    ['qwen:4b · Ollama', true], ['qwen:4b · LM Studio', true],
  ])
  expect(request.mock.calls.every(([url]) => new URL(url).hostname === '127.0.0.1')).toBe(true)
})

it('routes the chosen model to its serving runtime and rejects a disappeared model', async () => {
  let available = true
  const request = vi.fn(async (input: string | URL | Request, options?: RequestInit) => {
    if (String(input).endsWith('/api/tags')) return Response.json({ models: available ? [{ name: 'qwen:4b' }] : [] })
    expect(String(input)).toBe('http://127.0.0.1:11434/v1/chat/completions')
    expect(JSON.parse(String(options?.body)).model).toBe('qwen:4b')
    return new Response('data: {"choices":[{"delta":{"content":"Local reply"},"finish_reason":"stop"}]}\n\ndata: [DONE]\n\n',
      { headers: { 'content-type': 'text/event-stream' } })
  })
  vi.stubGlobal('fetch', request)
  const provider = new LocalProvider()
  const run = async () => {
    const response = []
    for await (const chunk of provider.createCompletion({ model: 'qwen:4b · Ollama', messages: [] })) response.push(chunk)
    return response
  }
  expect(await run()).toEqual([{ type: 'text', content: 'Local reply' }, { type: 'done' }])
  available = false
  await expect(run()).rejects.toThrow('unavailable')
  expect(request).toHaveBeenCalledTimes(3)
})

it('continues an Ollama tool run after its next request exceeds the server context', async () => {
  const nativeRequests: unknown[] = []
  let compatibleRequests = 0
  vi.stubGlobal('fetch', async (input: string, options?: RequestInit) => {
    if (input.endsWith('/api/tags')) return Response.json({ models: [{ name: 'qwen:4b' }] })
    if (input.endsWith('/v1/chat/completions')) {
      compatibleRequests++
      return Response.json(
        { error: { message: 'request (4303 tokens) exceeds the available context size (4096 tokens), try increasing it' } },
        { status: 400 },
      )
    }
    expect(input).toBe('http://127.0.0.1:11434/api/chat')
    nativeRequests.push(JSON.parse(String(options?.body)))
    const payload = nativeRequests.length === 1
      ? [{ message: { thinking: 'Need another file' } },
        { message: { tool_calls: [{ function: { name: 'read_file', arguments: { path: 'package.json' } } }] }, done: true }]
      : [{ message: { content: 'Finished' }, done: true }]
    return new Response(payload.map(item => JSON.stringify(item)).join('\n'))
  })

  const provider = new LocalProvider()
  await provider.configure({ toolsEnabled: true })
  const readme = { id: 'first-read', name: 'read_file', arguments: { path: 'README.md' } }
  const messages: Message[] = [
    { role: 'user', content: 'Read the project instructions' },
    { role: 'assistant', content: '', toolCalls: [readme], providerState: { ollamaThinking: 'Read the README' } },
    { role: 'tool', content: 'README contents', toolCallId: readme.id },
  ]
  const run = async () => {
    const chunks: CompletionChunk[] = []
    for await (const chunk of provider.createCompletion({ model: 'qwen:4b · Ollama', messages })) chunks.push(chunk)
    return chunks
  }
  const first = await run()
  expect(first.map(chunk => chunk.type)).toEqual(['reasoning', 'tool_call', 'provider_state', 'done'])
  expect(nativeRequests[0]).toMatchObject({
    options: { num_ctx: 8192 },
    messages: [
      { role: 'user' },
      { role: 'assistant', thinking: 'Read the README', tool_calls: [{ function: { name: 'read_file', arguments: readme.arguments } }] },
      { role: 'tool', content: 'README contents', tool_name: 'read_file' },
    ],
  })

  const call = first[1].toolCall!
  messages.push(
    { role: 'assistant', content: '', toolCalls: [call], providerState: first[2].providerState },
    { role: 'tool', content: 'Package contents', toolCallId: call.id },
  )
  expect(await run()).toEqual([{ type: 'text', content: 'Finished' }, { type: 'done' }])
  expect(nativeRequests[1]).toMatchObject({ options: { num_ctx: 8192 } })
  expect(compatibleRequests).toBe(1)
})

it.each([
  { initial: 2048, firstSize: 4096, limit: 8192 },
  { initial: 8192, firstSize: 12288, limit: 16384 },
  { initial: 16384, firstSize: 20480, limit: 32768 },
])('keeps the Ollama growth limit fixed for a run starting at $initial tokens', async ({ initial, firstSize, limit }) => {
  const requestedSizes: number[] = []
  const overflow = (required: number, available: number) => Response.json({
    error: { message: `request (${required} tokens) exceeds the available context size (${available} tokens), try increasing it` },
  }, { status: 400 })
  vi.stubGlobal('fetch', async (input: string, options?: RequestInit) => {
    if (input.endsWith('/api/tags')) return Response.json({ models: [{ name: 'qwen:4b' }] })
    if (input.endsWith('/v1/chat/completions')) return overflow(initial + 1, initial)
    const size = JSON.parse(String(options?.body)).options.num_ctx
    requestedSizes.push(size)
    if (requestedSizes.length === 2) return overflow(limit - 100, size)
    if (requestedSizes.length === 4) return overflow(limit + 100, size)
    return new Response('{"message":{"content":"OK"},"done":true}')
  })

  const provider = new LocalProvider()
  const messages: Message[] = [{ role: 'user', content: 'Test' }]
  const run = async () => {
    const chunks: CompletionChunk[] = []
    for await (const chunk of provider.createCompletion({ model: 'qwen:4b · Ollama', messages })) chunks.push(chunk)
    return chunks
  }
  const expected = [{ type: 'text', content: 'OK' }, { type: 'done' }]
  expect(await run()).toEqual(expected)
  expect(await run()).toEqual(expected)
  await expect(run()).rejects.toThrow('context limit')
  expect(requestedSizes).toEqual([firstSize, firstSize, limit, limit])
})

it('expands context for an explicitly configured local Ollama endpoint', async () => {
  const paths: string[] = []
  vi.stubGlobal('fetch', async (input: string, options?: RequestInit) => {
    paths.push(new URL(input).pathname)
    if (input.endsWith('/v1/chat/completions')) return Response.json({
      error: { message: 'request (4300 tokens) exceeds the available context size (4096 tokens)' },
    }, { status: 400 })
    expect(JSON.parse(String(options?.body)).options.num_ctx).toBe(8192)
    return new Response('{"message":{"content":"Recovered"},"done":true}')
  })
  const provider = new CompatibleProvider('ollama')
  await provider.configure({ endpoint: 'http://127.0.0.1:11434/v1', apiKey: '' })
  const chunks = []
  for await (const chunk of provider.createCompletion({ model: 'qwen:4b', messages: [{ role: 'user', content: 'Test' }] })) chunks.push(chunk)
  expect(chunks).toContainEqual({ type: 'text', content: 'Recovered' })
  expect(paths).toEqual(['/v1/chat/completions', '/api/chat'])
})

it('distinguishes a stream without a completion marker after context growth', async () => {
  vi.stubGlobal('fetch', async (input: string) => {
    if (input.endsWith('/v1/chat/completions')) return Response.json({
      error: { message: 'request (4300 tokens) exceeds the available context size (4096 tokens)' },
    }, { status: 400 })
    return new Response('{"message":{"content":"Partial answer"},"done":false}\n')
  })
  const provider = new CompatibleProvider('ollama')
  await provider.configure({ endpoint: 'http://127.0.0.1:11434/v1', apiKey: '' })
  const run = async () => {
    for await (const chunk of provider.createCompletion({ model: 'qwen:4b', messages: [{ role: 'user', content: 'Test' }] })) void chunk
  }
  const result = await run().then(() => null, error => describeFailure(error, 'run'))
  expect(result).toMatchObject({ code: 'incomplete-response', message: 'Ollama closed the response without sending its completion marker.' })
})
