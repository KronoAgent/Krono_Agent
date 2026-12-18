import OpenAI from 'openai'
import type {
  ProviderAdapter,
  ProviderConfig,
  ConnectionTestResult,
  Model,
  ModelCapabilities,
  CompletionRequest,
  CompletionChunk,
} from '../types'

export class OpenAIProvider implements ProviderAdapter {
  id = 'openai'
  name = 'OpenAI'
  private client: OpenAI | null = null
  private apiKey: string | null = null

  async configure(config: ProviderConfig): Promise<void> {
    this.apiKey = config.apiKey as string
    this.client = new OpenAI({
      apiKey: this.apiKey,
      dangerouslyAllowBrowser: false, // Only for Node.js (main process)
    })
  }

  async testConnection(): Promise<ConnectionTestResult> {
    if (!this.client) {
      return { success: false, error: 'Not configured' }
    }

    try {
      const start = Date.now()
      await this.client.models.list()
      const latencyMs = Date.now() - start
      return { success: true, latencyMs }
    } catch (error) {
      return {
        success: false,
        diagnostic: describeFailure(error, 'test'),
      }
    }
  }

  async listModels(): Promise<Model[]> {
    if (!this.client) throw new Error('Not configured')

    try {
      const response = await this.client.models.list()
      return response.data
        .filter((m) => /^(gpt-|chatgpt-|o[1-9](?:-|$))/.test(m.id))
        .map((m) => ({
          id: m.id,
          providerId: this.id,
          name: m.id,
          createdAt: m.created > 0 ? m.created * 1000 : undefined,
          capabilities: this.getCapabilitiesForModel(m.id),
        }))
    } catch (error) {
      console.error('Failed to list models:', error)
      return []
    }
  }

  getModelCapabilities(modelId: string): ModelCapabilities {
    return this.getCapabilitiesForModel(modelId)
  }

  private getCapabilitiesForModel(modelId: string): ModelCapabilities {
    const modelFamily = modelId.replace(/-\d{4}-\d{2}-\d{2}$/, '')
    const fast = /^(gpt-6\.2-(astra|sol)|gpt-6\.1-(sol|terra)|gpt-6-(astra|sol|luna)|gpt-5\.6-sol|gpt-5\.4(-mini)?|gpt-5\.2)$/.test(modelFamily)
    const flagship = /^gpt-6(\.2-(astra|sol)|\.1-(sol|terra)|-(astra|sol|luna))$/.test(modelFamily)
    if (modelFamily === 'gpt-5-mini' || fast) {
      return {
        supportsTools: true,
        supportsImages: true,
        supportsReasoningEffort: true,
        reasoningEfforts: flagship ? (['gpt-6.1-terra', 'gpt-6-luna'].includes(modelFamily)
          ? ['none', 'low', 'medium', 'high', 'xhigh', 'max'] : ['low', 'medium', 'high', 'xhigh', 'max']) : undefined,
        supportsFastMode: fast,
        supportsStructuredOutput: true,
        contextWindow: modelFamily.startsWith('gpt-6.2-') ? 1050000 : 400000,
        maxOutputTokens: 128000,
        streamingSupported: true,
      }
    }

    // GPT-4 and GPT-4 Turbo
    if (modelId.includes('gpt-4')) {
      return {
        supportsTools: true,
        supportsImages: modelId.includes('vision'),
        supportsReasoningEffort: false,
        supportsStructuredOutput: true,
        contextWindow: modelId.includes('turbo') ? 128000 : 8192,
        maxOutputTokens: 4096,
        streamingSupported: true,
      }
    }

    // GPT-3.5
    if (modelId.includes('gpt-3.5')) {
      return {
        supportsTools: true,
        supportsImages: false,
        supportsReasoningEffort: false,
        supportsStructuredOutput: false,
        contextWindow: 16385,
        maxOutputTokens: 4096,
        streamingSupported: true,
      }
    }

    // o1 models
    if (modelId.includes('o1')) {
      return {
        supportsTools: false,
        supportsImages: false,
        supportsReasoningEffort: true,
        supportsStructuredOutput: false,
        contextWindow: 128000,
        maxOutputTokens: 32768,
        streamingSupported: false,
      }
    }

    // Default capabilities
    return {
      supportsTools: false,
      supportsImages: false,
      supportsReasoningEffort: false,
      supportsStructuredOutput: false,
      contextWindow: 4096,
      maxOutputTokens: 2048,
      streamingSupported: true,
    }
  }

  async *createCompletion(request: CompletionRequest): AsyncIterable<CompletionChunk> {
    if (!this.client) throw new Error('Not configured')

    const input = request.messages.flatMap((message): any[] => {
      if (message.role === 'tool') return [{
        type: 'function_call_output', call_id: message.toolCallId,
        output: message.imagePng ? [
          { type: 'input_text', text: message.content },
          { type: 'input_image', image_url: `data:image/png;base64,${message.imagePng}`, detail: 'auto' },
        ] : message.content,
      }]
      if (message.toolCalls) return message.toolCalls.map(call => ({ type: 'function_call', call_id: call.id, name: call.name, arguments: JSON.stringify(call.arguments) }))
      if (message.role === 'user' && (message.imagePng || message.attachments?.length)) {
        const content: OpenAI.Responses.ResponseInputContent[] = [{ type: 'input_text', text: message.content }]
        if (message.imagePng) content.push({ type: 'input_image', image_url: `data:image/png;base64,${message.imagePng}`, detail: 'auto' })
        for (const file of message.attachments ?? []) {
          const data = `data:${file.mediaType};base64,${file.base64}`
          content.push(file.mediaType.startsWith('image/')
            ? { type: 'input_image', image_url: data, detail: 'auto' }
            : { type: 'input_file', filename: file.name, file_data: data })
        }
        return [{ role: 'user', content }]
      }
      return [{ role: message.role, content: message.content }]
    })
    const parameters = {
      model: request.model,
      input,
      tools: request.tools?.map(tool => ({ type: 'function' as const, name: tool.name, description: tool.description, parameters: tool.inputSchema, strict: false })),
      ...(request.fastMode && this.getCapabilitiesForModel(request.model).supportsFastMode ? { service_tier: 'priority' as const } : {}),
      ...(request.maxTokens ? { max_output_tokens: request.maxTokens } : {}),
      stream: true as const,
      store: false,
    }
    const options = { signal: request.signal }
    const reasoning = request.reasoningEffort ? { effort: request.reasoningEffort } : undefined
    const summarizeReasoning = request.reasoningEffort !== 'none' && this.getCapabilitiesForModel(request.model).supportsReasoningEffort
    const client = this.client
    const stream = await client.responses.create({
      ...parameters, ...(summarizeReasoning ? { reasoning: { ...reasoning, summary: 'auto' as const } } : reasoning ? { reasoning } : {})
    }, options).catch(error => {
      // Accounts or models without summaries can still use their selected reasoning effort.
      if (!summarizeReasoning || !(error instanceof OpenAI.APIError) || ![400, 403].includes(error.status ?? 0) ||
          !/reasoning[._ ]summary|reasoning summaries/i.test(`${error.param ?? ''} ${error.message}`)) throw error
      return client.responses.create({ ...parameters, reasoning }, options)
    })
    const phases = new Map<string, CompletionChunk['textPhase']>()
    const toolActivity = new Map<number, string>()
    for await (const event of stream) {
      if (event.type === 'response.output_item.added' && event.item.type === 'message' && event.item.id)
        phases.set(event.item.id, event.item.phase === 'final_answer' ? 'final' : event.item.phase ?? undefined)
      if (event.type === 'response.output_text.delta') yield { type: 'text', content: event.delta, textPhase: phases.get(event.item_id) }
      if (event.type === 'response.reasoning_summary_text.delta') yield { type: 'reasoning', content: event.delta }
      if (event.type === 'response.output_item.added' && event.item.type === 'function_call') {
        const id = toolActivity.get(event.output_index) ?? event.item.call_id
        if (id && !toolActivity.has(event.output_index)) {
          if (Number.isInteger(event.output_index)) toolActivity.set(event.output_index, id)
          yield { type: 'tool_call_start', toolStart: { id, name: event.item.name || 'Tool call' } }
        }
      }
      if (event.type === 'response.function_call_arguments.delta' && !toolActivity.has(event.output_index)) {
        toolActivity.set(event.output_index, event.item_id)
        yield { type: 'tool_call_start', toolStart: { id: event.item_id, name: 'Tool call' } }
      }
      if (event.type === 'response.output_item.done' && event.item.type === 'function_call') {
        const activityId = toolActivity.get(event.output_index)
        yield { type: 'tool_call', toolCall: { id: event.item.call_id,
          ...(activityId && activityId !== event.item.call_id ? { activityId } : {}),
          name: event.item.name, arguments: JSON.parse(event.item.arguments), rawArguments: event.item.arguments } }
      }
      if (event.type === 'response.completed') {
        const usage = event.response.usage
        yield { type: 'done', usage: usage ? { promptTokens: usage.input_tokens, completionTokens: usage.output_tokens, totalTokens: usage.total_tokens } : undefined }
      }
      if (event.type === 'response.incomplete')
        throw Object.assign(new Error('Provider could not complete the response'), { code: event.response?.incomplete_details?.reason })
      if (event.type === 'response.failed')
        throw Object.assign(new Error(event.response?.error?.message ?? 'Provider could not complete the response'), { code: event.response?.error?.code })
      if (event.type === 'error') throw Object.assign(new Error(event.message), { code: event.code })
    }
  }

  async cancelCompletion(_requestId: string): Promise<void> {
    // OpenAI doesn't support cancellation via API
    // Would need to track AbortController per request
    throw new Error('Cancellation not implemented')
  }

  private convertTools(tools: any[]): any[] {
    return tools.map((tool) => ({
      type: 'function',
      function: {
        name: tool.name,
        description: tool.description,
        parameters: tool.inputSchema,
      },
    }))
  }
}
import { describeFailure } from '../diagnostics'
