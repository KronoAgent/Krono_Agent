import { isContextOverflow } from './context-window'

export interface FailureDiagnostic {
  code: string
  message: string
  status?: number
  detail?: string
}

type ErrorInfo = Error & { status?: unknown; code?: unknown; error?: { message?: unknown } }

function providerDetail(error: unknown, summary: string, status: number | undefined, credential: string): string | undefined {
  const errors = error instanceof Error ? [error.cause, error] : []
  const lines = status ? [`HTTP ${status}`] : []
  for (const candidate of errors) {
    if (!(candidate instanceof Error) || candidate instanceof SyntaxError) continue
    const info = candidate as ErrorInfo
    const raw = typeof info.error?.message === 'string' ? info.error.message : info.message
    const detail = raw.replace(/[\u0000-\u001f]+/g, ' ').trim()
    // Keep free-form provider responses containing credentials, request dumps, or opaque tokens out of the UI and logs.
    if (status === 401 || status === 403 || !detail || detail === summary ||
        (credential && detail.includes(credential)) ||
        /[{}]|(?:^|\s)\[|https?:\/\/\S+[@?]|\b(?:authorization|api[ _-]?key|password|secret|cookie|bearer|private key|headers|request body|prompt|access token)\b|(?:\b[\w-]{24,}\b)/i.test(detail)) continue
    lines.push(detail.length > 600 ? detail.slice(0, 599) + '…' : detail)
    break
  }
  return lines.length ? lines.join('\n') : undefined
}

export function describeFailure(error: unknown, phase: 'run' | 'test' | 'models', credential = ''): FailureDiagnostic {
  const response = error as { status?: unknown; code?: unknown; cause?: { status?: unknown; code?: unknown } } | null
  const rawStatus = response?.status ?? response?.cause?.status
  const status = typeof rawStatus === 'number' && Number.isInteger(rawStatus) && rawStatus >= 400 && rawStatus <= 599 ? rawStatus : undefined
  const message = error instanceof Error ? error.message : ''
  const code = response?.code ?? response?.cause?.code
  const report = (code: string, message: string, http = status) =>
    ({ code, message, status: http, detail: providerDetail(error, message, http, credential) })

  if (message === 'Run cancelled') return report('cancelled', 'Run cancelled.')
  if (message === 'Run time budget exceeded') return report('run-time-limit', 'The run reached its 30-minute time limit.')
  if (message === 'Tool-call budget exceeded') return report('tool-limit', 'The run reached its tool-call limit.')
  if (message === 'Model did not finish sending a tool call') return report('invalid-tool-input', message + '.')
  if (message === 'Stopped after three failures of the same tool action') return report('repeated-tool-failure', 'The same tool action failed three times. The agent stopped retrying it.')
  if (message === 'Model requested a tool unavailable in the current mode') return report('tool-unavailable', message + '.')
  if (status === 401 || /api.key.invalid|incorrect api key|invalid api key|invalid x-api-key|unauthenticated/i.test(message))
    return report('credential-rejected', 'The provider rejected the API key. Check the key in Settings → Models.')
  if (status === 403 || message === 'Provider authentication or model access denied. Check the key and model permissions.')
    return report('access-denied', 'The provider denied access. Check the API key and model permissions.')
  if (status === 404) return report('unavailable', 'The provider endpoint or model could not be found.')
  if (status === 429 || message.startsWith('Provider rate limit or quota reached.')) {
    const delay = /Retry in (\d{1,5}) seconds\.$/.exec(message)?.[1]
    return report('rate-limit', 'Provider rate limit or quota reached.' + (delay ? ` Retry in ${delay} seconds.` : ' Check your provider quota before retrying.'))
  }
  if (status && status >= 500 || message === 'Provider is temporarily unavailable. Try again later.')
    return report('provider-unavailable', 'The provider is temporarily unavailable. Try again later.')

  // Preserve diagnostics authored by Krono. Server response bodies can include credentials or user data.
  const localFailures = new Map([
    ['The local model server returned a response that Krono could not decode.', 'invalid-response'],
    ['The local model ended the response with an unsupported completion status.', 'incomplete-response'],
    ['The local model hit its token limit before finishing. Start a shorter chat or increase the context limit in the model server.', 'token-limit'],
    ['The local model disconnected before finishing. Check that its server is still running, then retry.', 'disconnected'],
    ['The local model sent an incomplete tool call. Retry the task or choose a model with stronger tool support.', 'invalid-tool-input'],
    ['The local model server timed out. Check whether the model is still loading or busy.', 'timeout'],
    ['Could not connect to the local model server. Start the server and verify the endpoint in Settings.', 'connection-failed'],
    ['The local model or API endpoint was not found. Check the model name and server URL in Settings.', 'unavailable'],
    ['The local model does not support tools. Switch to Chat mode or select a model with tool support.', 'tool-unavailable'],
    ['The request exceeds the local model’s context limit. Start a shorter chat or increase the server’s context limit.', 'context-limit'],
    ['No local models found. Start Ollama, LM Studio or Jan and make a model available.', 'no-models'],
    ['Ollama ran out of memory while using a larger context.', 'local-out-of-memory'],
    ['Ollama’s model process stopped before finishing.', 'local-runner-stopped'],
    ['Ollama failed during generation with a larger context.', 'local-generation-failed'],
    ['Ollama disconnected before finishing its response.', 'disconnected'],
    ['Ollama closed the response without sending its completion marker.', 'incomplete-response'],
    ['The connection to Ollama was interrupted while reading the response.', 'disconnected'],
    ['Ollama returned an empty response.', 'incomplete-response'],
    ['Could not connect to Ollama while using a larger context.', 'connection-failed'],
    ['Krono could not read the response from Ollama while using a larger context.', 'invalid-response'],
  ])
  if (localFailures.has(message)) return report(localFailures.get(message)!, message)
  if (code === 'context_length_exceeded' || isContextOverflow(error))
    return report('context-limit', 'The request exceeded the model’s context window. Start a shorter chat or use a model with a larger context window.')
  if (/^(?:max_output_tokens|max_tokens)$/.test(String(code)) || /reached its (?:output )?token limit/i.test(message))
    return report('token-limit', 'The model reached its output token limit before it could finish.')
  if (code === 'content_filter') return report('content-filter', 'The provider stopped the response because of its content filter.')
  const localStatus = /^(The local model server (?:failed during generation|rejected the generation request)|Ollama could not continue with a larger context) \(HTTP ([45]\d\d)\)\.$/.exec(message)
  if (localStatus) return report('local-http-failure', message, Number(localStatus[2]))
  if (code === 'ETIMEDOUT' || /timeout/i.test(error instanceof Error ? error.name : '') || /timed out|timeout/i.test(message) || status === 408)
    return report('timeout', 'The provider did not respond before the request timed out.')
  if (/connection error|fetch failed|connect econn|network error/i.test(message))
    return report('connection-failed', 'Krono could not reach the provider. Check the network and provider address.')
  if (phase === 'test' || phase === 'models')
    return report('model-discovery-failed', 'Krono could not list models. Check the provider address, credentials, and permissions.')
  return report('run-failed', 'The provider or agent engine could not finish the run.')
}
