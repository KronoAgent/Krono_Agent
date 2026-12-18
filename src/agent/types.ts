// Agent execution types

export interface ProviderAdapter {
  id: string
  name: string
  
  // Configuration
  configure(config: ProviderConfig): Promise<void>
  testConnection(): Promise<ConnectionTestResult>
  
  // Models
  listModels(): Promise<Model[]>
  getModelCapabilities(modelId: string): ModelCapabilities
  
  // Inference
  createCompletion(request: CompletionRequest): AsyncIterable<CompletionChunk>
  cancelCompletion(requestId: string): Promise<void>
}

export interface ProviderConfig {
  apiKey?: string
  endpoint?: string
  [key: string]: unknown
}

export interface ConnectionTestResult {
  success: boolean
  error?: string
  diagnostic?: import('./diagnostics').FailureDiagnostic
  latencyMs?: number
}

export interface Model {
  id: string
  providerId: string
  name: string
  createdAt?: number
  capabilities: ModelCapabilities
}

export interface ModelCapabilities {
  supportsTools: boolean
  supportsImages: boolean
  supportsReasoningEffort: boolean
  reasoningEfforts?: ReasoningEffort[]
  supportsFastMode?: boolean
  supportsStructuredOutput: boolean
  contextWindow: number
  maxOutputTokens: number
  streamingSupported: boolean
}

export type ReasoningEffort = 'none' | 'low' | 'medium' | 'high' | 'xhigh' | 'max'

export interface CompletionRequest {
  requiredTool?: string
  model: string
  messages: Message[]
  tools?: Tool[]
  temperature?: number
  maxTokens?: number
  reasoningEffort?: ReasoningEffort
  fastMode?: boolean
  signal?: AbortSignal
  stream?: boolean
}

export interface Message {
  role: 'user' | 'assistant' | 'system' | 'tool'
  content: string
  imagePng?: string
  attachments?: Array<{ name: string; mediaType: string; base64: string }>
  toolCallId?: string
  toolCalls?: ToolCall[]
  providerState?: Record<string, unknown>
}

export interface Tool {
  name: string
  description: string
  inputSchema: Record<string, unknown>
}

export interface CompletionChunk {
  type: 'text' | 'reasoning' | 'thinking' | 'tool_call_start' | 'tool_call' | 'done' | 'error' | 'provider_state'
  textPhase?: 'commentary' | 'final'
  content?: string
  providerState?: Record<string, unknown>
  toolCall?: ToolCall
  toolStart?: Pick<ToolCall, 'id' | 'name'>
  usage?: Usage
  error?: Error
}

export interface ToolCall {
  id: string
  activityId?: string
  name: string
  arguments: Record<string, unknown>
  /** Exact provider JSON when its protocol supplies the arguments as text. */
  rawArguments?: string
}

export interface Usage {
  promptTokens: number
  completionTokens: number
  totalTokens: number
}

export interface ToolDefinition {
  name: string
  description: string
  inputSchema: unknown // Zod schema
  capabilities: ToolCapabilities
  
  execute(input: unknown, context: ExecutionContext): Promise<ToolResult>
  cancel?(executionId: string): Promise<void>
}

export interface ToolCapabilities {
  requiresPermission: 'none' | 'read' | 'write' | 'execute' | 'desktop'
  canCancel: boolean
  longRunning: boolean
}

export interface ExecutionContext {
  projectDirs: string[]
  scratchDir?: string
  permissions: 'ask' | 'project' | 'full'
  signal?: AbortSignal
  // Private redaction values; never serialize into model/tool requests.
  redactValues?: readonly string[]
  requestApproval(action: ApprovalRequest): Promise<ApprovalResult>
  emitProgress(progress: Progress): void
  emitFileChange?(change: { path: string; before: string; after: string; partial?: boolean }): void
  emitFileTrackingPartial?(): void
}

export interface ApprovalRequest {
  id: string
  action: string
  target: string
  details: Record<string, unknown>
}

export interface ApprovalResult {
  approved: boolean
  applyToSimilar?: boolean
}

export interface Progress {
  message: string
  percentage?: number
  terminalPhase?: 'start' | 'finish'
}

export interface ToolResult {
  success: boolean
  imagePng?: string
  output?: string
  error?: string
  artifacts?: Artifact[]
}

export interface Artifact {
  type: 'file' | 'image' | 'data'
  name: string
  content: string
  mimeType?: string
}
