import { beforeEach, describe, expect, it, vi } from 'vitest'
const { create } = vi.hoisted(() => ({ create: vi.fn() }))
vi.mock('openai', () => ({ default: class { responses = { create }; models = { list: vi.fn() } } }))
import { OpenAIProvider } from './openai'

async function* events(items: unknown[]) { for (const item of items) yield item }
describe('OpenAI Responses transport', () => {
  beforeEach(() => create.mockReset())
  it('sends pasted PNG data as image input alongside the prompt', async () => {
    create.mockResolvedValue(events([]))
    const provider = new OpenAIProvider(); await provider.configure({ apiKey: 'test-placeholder' })
    const imagePng = 'iVBORw0KGgo='
    for await (const chunk of provider.createCompletion({ model: 'test-model', messages: [{ role: 'user', content: 'Describe this', imagePng }] })) void chunk
    expect(create.mock.calls[0][0].input).toEqual([{ role: 'user', content: [
      { type: 'input_text', text: 'Describe this' },
      { type: 'input_image', image_url: `data:image/png;base64,${imagePng}`, detail: 'auto' },
    ] }])
  })
  it('uses Responses without storing content and omits tools for plain chat', async () => {
    create.mockResolvedValue(events([{ type: 'response.output_text.delta', delta: 'Hello' }, { type: 'response.completed', response: { usage: { input_tokens: 1, output_tokens: 2, total_tokens: 3 } } }]))
    const provider = new OpenAIProvider(); await provider.configure({ apiKey: 'test-placeholder' })
    const chunks = []
    for await (const chunk of provider.createCompletion({ model: 'test-model', messages: [{ role: 'user', content: 'Hi' }] })) chunks.push(chunk)
    expect(create.mock.calls[0][0].tools).toBeUndefined()
    expect(create.mock.calls[0][0].store).toBe(false)
    expect(chunks[0]).toEqual({ type: 'text', content: 'Hello' })
    expect(chunks.at(-1)?.usage?.totalTokens).toBe(3)
  })
  it('sends files and screenshots as typed Responses input', async () => {
    create.mockResolvedValue(events([]))
    const provider = new OpenAIProvider(); await provider.configure({ apiKey: 'test-placeholder' })
    const imagePng = 'iVBORw0KGgo='
    const messages = [
      { role: 'user' as const, content: 'Compare these files', attachments: [
        { name: 'report.pdf', mediaType: 'application/pdf', base64: 'JVBERg==' },
        { name: 'capture.png', mediaType: 'image/png', base64: imagePng },
      ] },
      { role: 'tool' as const, toolCallId: 'screenshot', content: 'Saved to temporary files', imagePng },
    ]
    for await (const chunk of provider.createCompletion({ model: 'test-model', messages })) void chunk
    const [user, screenshot] = create.mock.calls[0][0].input
    expect(user.content.map((part: { type: string }) => part.type)).toEqual(['input_text', 'input_file', 'input_image'])
    expect(user.content[1]).toEqual({ type: 'input_file', filename: 'report.pdf', file_data: 'data:application/pdf;base64,JVBERg==' })
    expect(screenshot.output[1]).toMatchObject({ type: 'input_image', image_url: 'data:image/png;base64,' + imagePng })
  })
  it('parses complete tool arguments and returns function outputs on the wire', async () => {
    create.mockResolvedValue(events([
      { type: 'response.output_item.added', output_index: 0, item: { type: 'function_call', id: 'fc1', call_id: 'c1', name: 'read_file', arguments: '' } },
      { type: 'response.function_call_arguments.delta', item_id: 'fc1', output_index: 0, delta: '{"path":' },
      { type: 'response.output_item.done', output_index: 0, item: { type: 'function_call', id: 'fc1', call_id: 'c1', name: 'read_file', arguments: '{"path":"test.txt"}' } },
    ]))
    const provider = new OpenAIProvider(); await provider.configure({ apiKey: 'test-placeholder' })
    const chunks = []
    for await (const chunk of provider.createCompletion({ model: 'test-model', messages: [{ role: 'tool', toolCallId: 'previous', content: 'result' }] })) chunks.push(chunk)
    expect(chunks).toHaveLength(2)
    expect(chunks[0]).toEqual({ type: 'tool_call_start', toolStart: { id: 'c1', name: 'read_file' } })
    expect(chunks[1].toolCall?.arguments).toEqual({ path: 'test.txt' })
    expect(create.mock.calls[0][0].input[0]).toEqual({ type: 'function_call_output', call_id: 'previous', output: 'result' })
  })
  it('requests priority processing only for a supported model that explicitly opts in', async () => {
    create.mockResolvedValue(events([]))
    const provider = new OpenAIProvider(); await provider.configure({ apiKey: 'test-placeholder' })
    const variants = [
      { model: 'gpt-6.2-sol', fastMode: true },
      { model: 'gpt-5-mini', fastMode: true },
      { model: 'gpt-6.2-sol', fastMode: false },
    ]
    for (const variant of variants)
      for await (const chunk of provider.createCompletion({ ...variant, messages: [] })) void chunk
    expect(create.mock.calls.map(([request]) => request.service_tier)).toEqual(['priority', undefined, undefined])
  })
  it('propagates cancellation and provider failure', async () => {
    create.mockResolvedValue(events([{ type: 'response.failed' }]))
    const provider = new OpenAIProvider(); await provider.configure({ apiKey: 'test-placeholder' })
    const controller = new AbortController()
    await expect((async () => { for await (const item of provider.createCompletion({ model: 'test-model', messages: [], signal: controller.signal })) void item })()).rejects.toThrow('could not complete')
    expect(create.mock.calls[0][1].signal).toBe(controller.signal)
  })
})
