import { describe, it, expect } from 'vitest'
import { z } from 'zod'
import { mkdtemp, readFile, realpath, rm, writeFile } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { AgentRuntime } from './runtime'
import type { CompletionRequest, ProviderAdapter, ToolDefinition } from './types'

function provider(responses: any[][]) {
  const requests: CompletionRequest[] = []
  const adapter = {
    id: 'test',
    async configure() {},
    getModelCapabilities(model: string) { return { supportsReasoningEffort: model === 'reasoning-model' } },
    async *createCompletion(request: CompletionRequest) {
      requests.push(structuredClone({ ...request, signal: undefined }))
      for (const chunk of responses.shift() ?? [{ type: 'done' }]) yield chunk
    },
  } as unknown as ProviderAdapter
  return { adapter, requests }
}
const call = { type: 'tool_call', toolCall: { id: 'call-1', name: 'write_test', arguments: { value: 'ok' } } }
describe('agent execution boundaries', () => {
  it('checks a claimed local write against tool results and retries an explicit write request', async () => {
    const folder = await mkdtemp(join(tmpdir(), 'krono-write-retry-'))
    try {
      const fake = provider([
        [{ type: 'text', content: 'I will write it.\n\n[[FINAL]]\nSaved already.' }],
        [{ type: 'tool_call', toolCall: { id: 'save', name: 'write_file', arguments: { path: 'proof.txt', content: 'saved' } } }],
        [{ type: 'text', content: '[[FINAL]]\nThe file is saved.' }],
      ])
      const runtime = new AgentRuntime()
      runtime.registerProvider({ ...fake.adapter, id: 'ollama' })
      const final: string[] = []
      for await (const chunk of runtime.execute([{ role: 'user', content: 'Use write_file to save proof.txt' }],
        { mode: 'agent', permissions: 'project', providerId: 'ollama', modelId: 'test', projectDirs: [folder] }))
        if (chunk.textPhase === 'final') final.push(chunk.content!)
      expect(final).toEqual(['The file is saved.'])
      expect(fake.requests[1].requiredTool).toBe('write_file')
      expect(await readFile(join(folder, 'proof.txt'), 'utf8')).toBe('saved')
    } finally { await rm(folder, { recursive: true, force: true }) }
  })

  it('labels only a declared final reply and announces immediate read tools before completing them', async () => {
    const folder = await mkdtemp(join(tmpdir(), 'krono-workflow-test-'))
    try {
      await writeFile(join(folder, 'input.txt'), 'example')
      const fake = provider([
        [{ type: 'text', content: 'Checking the folder.' },
          { type: 'tool_call', toolCall: { id: 'list', name: 'list_files', arguments: { path: '.' } } },
          { type: 'tool_call', toolCall: { id: 'read', name: 'read_file', arguments: { path: 'input.txt' } } }],
        [{ type: 'text', content: '[[FI' }, { type: 'text', content: 'NAL]]\n' }, { type: 'text', content: 'Finished.' }],
      ])
      const runtime = new AgentRuntime()
      runtime.registerProvider(fake.adapter)
      const timeline: string[] = []
      for await (const chunk of runtime.execute([{ role: 'user', content: 'Check the folder' }],
        { mode: 'agent', permissions: 'project', providerId: 'test', modelId: 'test', projectDirs: [folder],
          emitToolActivity: call => timeline.push(call.id + ':' + (call.succeeded ?? 'in progress')) })) {
        if (chunk.type === 'text') timeline.push((chunk.textPhase ?? 'work') + ':' + chunk.content)
        if (chunk.type === 'thinking') timeline.push('thinking')
      }
      expect(timeline).toEqual(['thinking', 'work:Checking the folder.', 'list:in progress', 'read:in progress',
        'list:true', 'read:true', 'thinking', 'final:Finished.'])
    } finally { await rm(folder, { recursive: true, force: true }) }
  })

  it('reports cancellation when the provider closes its stream without a final chunk', async () => {
    const controller = new AbortController()
    const runtime = new AgentRuntime()
    const fake = provider([])
    runtime.registerProvider({ ...fake.adapter, createCompletion() {
      controller.abort()
      return (async function* () { yield* [] })()
    } })
    const run = async () => {
      for await (const chunk of runtime.execute([], {
        mode: 'agent', permissions: 'project', providerId: 'test', modelId: 'test', signal: controller.signal,
      })) void chunk
    }
    await expect(run()).rejects.toThrow('Run cancelled')
  })

  it('summarizes on context overflow and resumes with the same task and tools', async () => {
    const task = { role: 'user' as const, content: 'Finish the calculator fix' }
    const fake = provider([
      [call],
      [{ type: 'error', error: Object.assign(new Error('Too many input tokens'), { code: 'context_length_exceeded' }) }],
      [{ type: 'text', content: 'The earlier write succeeded. Verify the buttons.' }, { type: 'done' }],
      [{ type: 'text', content: 'The calculator buttons now work.' }, { type: 'done' }],
    ])
    const runtime = new AgentRuntime()
    runtime.registerProvider(fake.adapter)
    let writes = 0
    runtime.registerTools([{ name: 'write_test', description: '', inputSchema: z.object({ value: z.string() }),
      capabilities: { requiresPermission: 'write', canCancel: false, longRunning: false }, execute: async () => {
        writes++
        return { success: true, output: 'Applied the change' }
      } }])
    const chunks = []
    for await (const chunk of runtime.execute([{ role: 'user', content: 'Earlier discussion '.repeat(500) }, task],
      { mode: 'agent', permissions: 'project', providerId: 'test', modelId: 'test' })) chunks.push(chunk)
    expect(writes).toBe(1)
    expect(fake.requests[2].tools).toBeUndefined()
    expect(fake.requests[2].messages[1].content).toContain('Applied the change')
    expect(fake.requests[3].tools).toEqual(fake.requests[0].tools)
    expect(fake.requests[3].messages.at(-1)).toEqual(task)
    expect(fake.requests[3].messages[1].content).toContain('The earlier write succeeded')
    expect(chunks.map(chunk => chunk.content).filter(Boolean)).toEqual(['The calculator buttons now work.'])
  })

  it('advertises and executes relative file tools in the first available project folder', async () => {
    const folder = await mkdtemp(join(tmpdir(), 'krono-project-test-'))
    try {
      await writeFile(join(folder, 'notes.txt'), 'Project notes')
      const missing = join(folder, 'disconnected')
      const fake = provider([
        [{ type: 'tool_call', toolCall: { id: 'list', name: 'list_files', arguments: { path: '.' } } }],
        [{ type: 'tool_call', toolCall: { id: 'read', name: 'read_file', arguments: { path: 'notes.txt' } } }],
        [{ type: 'tool_call', toolCall: { id: 'write', name: 'write_file', arguments: { path: 'notes.txt', content: 'Updated notes' } } }],
        [{ type: 'done' }],
      ])
      const runtime = new AgentRuntime()
      runtime.registerProvider(fake.adapter)
      for await (const chunk of runtime.execute([], { mode: 'agent', permissions: 'project', providerId: 'test', modelId: 'test', projectDirs: [missing, folder] })) void chunk
      expect(fake.requests[0].messages[0].content).toContain(await realpath(folder))
      expect(fake.requests[0].messages[0].content).not.toContain(missing)
      expect(fake.requests[0].messages[0].content).toContain('call list_files with path "."')
      expect(fake.requests[0].messages[0].content).toContain('For a new file or an explicit complete replacement, call write_file directly.')
      expect(fake.requests[0].tools?.map(tool => tool.name)).toEqual(expect.arrayContaining(['list_files', 'read_file', 'write_file']))
      expect(JSON.parse(fake.requests[1].messages.at(-1)!.content)).toMatchObject({ success: true })
      expect(JSON.parse(fake.requests[2].messages.at(-1)!.content)).toMatchObject({ success: true, output: 'Project notes' })
      expect(JSON.parse(fake.requests[3].messages.at(-1)!.content)).toMatchObject({ success: true })
      expect(await readFile(join(folder, 'notes.txt'), 'utf8')).toBe('Updated notes')
    } finally { await rm(folder, { recursive: true, force: true }) }
  })
  it('reports a streamed call where it begins and updates the same call after its input and execution', async () => {
    const runtime = new AgentRuntime()
    runtime.registerProvider(provider([[
      { type: 'reasoning', content: 'Before' },
      { type: 'tool_call_start', toolStart: { id: call.toolCall.id, name: call.toolCall.name } },
      { type: 'reasoning', content: 'During' },
      call,
    ], [{ type: 'reasoning', content: 'After' }, { type: 'done' }]]).adapter)
    runtime.registerTools([{ name: 'write_test', description: '', inputSchema: z.object({ value: z.string() }),
      capabilities: { requiresPermission: 'write', canCancel: false, longRunning: false }, execute: async () => ({ success: true }) }])
    const timeline: string[] = []
    for await (const chunk of runtime.execute([], {
      mode: 'agent', permissions: 'ask', modelId: 'test', providerId: 'test',
      emitToolActivity: update => timeline.push(`${update.id}: ${update.succeeded ?? update.inputJson ?? 'In progress'}`),
      requestApproval: async () => { timeline.push('Approval'); return { approved: true } },
    })) {
      if (chunk.type === 'reasoning') timeline.push(chunk.content!)
    }
    expect(timeline).toEqual(['Before', 'call-1: In progress', 'During', 'call-1: {"value":"ok"}', 'Approval', 'call-1: true', 'After'])
  })
  it('lets a local model correct invalid tool parameters before execution', async () => {
    const runtime = new AgentRuntime()
    const fake = provider([
      [{ type: 'tool_call', toolCall: { ...call.toolCall, id: 'invalid', arguments: { value: 42 } } }],
      [call],
      [{ type: 'done' }],
    ])
    runtime.registerProvider({ ...fake.adapter, id: 'ollama' })
    const values: unknown[] = []
    runtime.registerTools([{ name: 'write_test', description: '', inputSchema: z.object({ value: z.string() }),
      capabilities: { requiresPermission: 'write', canCancel: false, longRunning: false },
      execute: async input => { values.push(input); return { success: true } },
    }])
    for await (const _ of runtime.execute([], { mode: 'agent', permissions: 'project', modelId: 'test', providerId: 'ollama' })) void _
    expect(values).toEqual([{ value: 'ok' }])
    expect(fake.requests[1].messages.at(-1)).toMatchObject({
      role: 'tool', toolCallId: 'invalid', content: expect.stringContaining('invalid parameters for write_test'),
    })
  })
  it('forwards reasoning effort only to a model that supports it', async () => {
    const runtime = new AgentRuntime()
    const fake = provider([])
    runtime.registerProvider(fake.adapter)
    for (const modelId of ['reasoning-model', 'plain-model']) {
      for await (const chunk of runtime.execute([], { mode: 'chat', permissions: 'ask', providerId: 'test', modelId, reasoningEffort: 'high' })) void chunk
    }
    expect(fake.requests.map(request => request.reasoningEffort)).toEqual(['high', undefined])
  })
  it('omits command tools in Project mode and redacts provider credentials in results', async () => {
    const runtime = new AgentRuntime()
    const secret = 'fixture-private-provider-credential'
    const fake = provider([[{ type: 'tool_call', toolCall: { id: 'secret-test', name: 'echo_test', arguments: {} } }], [{ type: 'done' }]])
    runtime.registerProvider(fake.adapter); await runtime.configureProvider('test', secret)
    runtime.registerTools([{ name: 'echo_test', description: '', inputSchema: z.object({}), capabilities: { requiresPermission: 'none', canCancel: false, longRunning: false }, execute: async () => ({ success: true, output: secret }) }])
    for await (const chunk of runtime.execute([], { mode: 'agent', permissions: 'project', modelId: 'test', providerId: 'test' })) void chunk
    expect(fake.requests[0].tools?.some(tool => tool.name === 'run_command')).toBe(false)
    expect(fake.requests[0].messages[0].content).toContain('Shell commands and desktop tools are unavailable with Project permissions')
    expect(fake.requests[1].messages.at(-1)?.content).toContain('[redacted]')
    expect(fake.requests[1].messages.at(-1)?.content).not.toContain(secret)
  })
  it('omits tools in Chat mode and explains the limitation', async () => {
    const runtime = new AgentRuntime()
    const fake = provider([[{ type: 'text', content: 'Hi' }, { type: 'done' }]])
    runtime.registerProvider(fake.adapter)
    for await (const _ of runtime.execute([], { mode: 'chat', permissions: 'full', modelId: 'test', providerId: 'test' })) { void _ }
    expect(fake.requests[0].tools).toBeUndefined()
    expect(fake.requests[0].messages[0].content).toContain('cannot use any tools')
    expect(fake.requests[0].messages[0].content).not.toContain('full computer access')
    expect(fake.requests[0].messages[0].content).toContain('Permission selections do not enable actions')
  })
  it('keeps the original tool JSON for activity and removes credentials before publishing it', async () => {
    const runtime = new AgentRuntime()
    const raw = '{ "path" : "notes.txt", "escaped" : "\\u0061" }'
    const unsafe = { apiKey: 'fixture-unknown-credential', command: 'echo ok', nested: { token: 'fixture-session' } }
    runtime.registerProvider(provider([[{ type: 'tool_call', toolCall: {
      id: 'exact', name: 'inspect', arguments: JSON.parse(raw), rawArguments: raw
    } }, { type: 'tool_call', toolCall: { id: 'secret', name: 'inspect', arguments: unsafe } }], [{ type: 'done' }]]).adapter)
    runtime.registerTools([{ name: 'inspect', description: '', inputSchema: z.record(z.string(), z.unknown()),
      capabilities: { requiresPermission: 'none', canCancel: false, longRunning: false }, execute: async () => ({ success: true }) }])
    const inputs: string[] = []
    for await (const _ of runtime.execute([], { mode: 'agent', permissions: 'project', modelId: 'test', providerId: 'test',
      emitToolActivity: activity => { if (activity.inputJson !== undefined) inputs.push(activity.inputJson) } })) void _
    expect(inputs[0]).toBe(raw)
    expect(JSON.parse(inputs[1])).toEqual({ apiKey: '[redacted]', command: 'echo ok', nested: { token: '[redacted]' } })
  })
  it('rejects a mutating tool requested in Plan mode before execution', async () => {
    const runtime = new AgentRuntime()
    runtime.registerProvider(provider([[call]]).adapter)
    let executed = false
    runtime.registerTools([{ name: 'write_test', description: '', inputSchema: z.object({ value: z.string() }), capabilities: { requiresPermission: 'write', canCancel: false, longRunning: false }, execute: async () => { executed = true; return { success: true } } }])
    await expect((async () => { for await (const _ of runtime.execute([], { mode: 'plan', permissions: 'full', modelId: 'test', providerId: 'test' })) { void _ } })()).rejects.toThrow('unavailable')
    expect(executed).toBe(false)
  })
  it('denies writes without approval and sends tool results back after approval', async () => {
    const tool: ToolDefinition = { name: 'write_test', description: '', inputSchema: z.object({ value: z.string() }), capabilities: { requiresPermission: 'write', canCancel: false, longRunning: false }, execute: async () => ({ success: true, output: 'written' }) }
    for (const approved of [false, true]) {
      const runtime = new AgentRuntime()
      const fake = provider([[call], [{ type: 'text', content: 'Complete' }]])
      runtime.registerProvider(fake.adapter); runtime.registerTools([tool])
      const run = async () => { const chunks = []; for await (const chunk of runtime.execute([], { mode: 'agent', permissions: 'ask', modelId: 'test', providerId: 'test', requestApproval: async () => ({ approved }) })) chunks.push(chunk); return chunks }
      const chunks = await run()
      expect(chunks).toContainEqual({ type: 'text', content: 'Complete' })
      expect(fake.requests[1].messages.at(-1)).toMatchObject({ role: 'tool', content: expect.stringContaining(approved ? 'written' : 'declined approval') })
      expect(fake.requests[0].tools?.find(t => t.name === 'write_test')?.inputSchema).toHaveProperty('properties.value')
    }
  })
})
