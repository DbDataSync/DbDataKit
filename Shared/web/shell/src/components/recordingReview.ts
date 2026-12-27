import { isProduction, type ReleaseChannels } from '../channels'

/** One request and its answer as a person reviews them: the body as the file holds it, in words for one that is not text. */
export interface ReviewedExchange {
  method: string
  url: string
  /** The request's body as a hand-written recording matches it; a Runner's recording never keeps one. */
  requestBody: string | null
  status: number
  headers: [string, string][]
  /** The answer's body as text (JSON indented), or a sentence for a body kept as base64; null when there is none. */
  body: string | null
  /** Whether `body` is the base64 sentence rather than the answer's text. */
  binary: boolean
}

/** An `http-recording/1` file read for its review: the run's channel, the connection's address and each exchange in order. */
export interface ReviewedRecording {
  channel: string | null
  endpoint: string | null
  exchanges: ReviewedExchange[]
}

/** The format a recording's file declares in its `schema`. */
export const RECORDING_SCHEMA = 'http-recording/1'

/** The replacement a Runner writes for each secret value it read; the review marks it as something taken out. */
export const SECRET_MARK = '***'

/**
 * Reads the text of an `http-recording/1` file for the review screen; null when it is not one (the Workspace reads it again before it writes it, and names what is wrong).
 * Design: docs/integrations.md#recordings-of-a-run
 */
export function readRecording(text: string): ReviewedRecording | null {
  let root: unknown
  try { root = JSON.parse(text) } catch { return null }
  if (!root || typeof root !== 'object') return null
  const top = root as Record<string, unknown>
  if (top.schema !== RECORDING_SCHEMA || !Array.isArray(top.entries)) return null
  const exchanges: ReviewedExchange[] = []
  for (const item of top.entries as unknown[]) {
    const entry = (item ?? {}) as { request?: Record<string, unknown>; response?: Record<string, unknown> }
    const request = entry.request ?? {}
    const response = entry.response ?? {}
    const headers = response.headers && typeof response.headers === 'object' ? Object.entries(response.headers as Record<string, unknown>).map(([k, v]) => [k, String(v)] as [string, string]) : []
    let body: string | null = null
    let binary = false
    if (response.json !== undefined) body = JSON.stringify(response.json, null, 2)
    else if (typeof response.body === 'string') body = response.body
    else if (typeof response.body_base64 === 'string') { body = `Not text: ${Math.floor((response.body_base64.length * 3) / 4)} bytes, kept as base64.`; binary = true }
    const requestBody = request.json !== undefined ? JSON.stringify(request.json, null, 2) : typeof request.body === 'string' ? request.body : null
    exchanges.push({
      method: typeof request.method === 'string' ? request.method : 'GET',
      url: typeof request.url === 'string' ? request.url : '',
      requestBody,
      status: typeof response.status === 'number' ? response.status : 200,
      headers,
      body,
      binary,
    })
  }
  return {
    channel: typeof top.channel === 'string' ? top.channel : null,
    endpoint: typeof top.endpoint === 'string' ? top.endpoint : null,
    exchanges,
  }
}

/** The recording a step of an agent would add, from the step's arguments (`content` that reads as an `http-recording/1` file); null for any other step. */
export function recordingOfArguments(argumentsJson: string | null | undefined): ReviewedRecording | null {
  if (!argumentsJson) return null
  try {
    const args = JSON.parse(argumentsJson) as { content?: unknown }
    return typeof args?.content === 'string' ? readRecording(args.content) : null
  } catch {
    return null
  }
}

/** What a recording made by a Runner never holds, as the review says it under its title. */
export const RECORDING_LEFT_OUT =
  'Left out of every recording a Runner makes: each request\'s headers and body, a user name in an address, query parameters named like a credential, and the answer headers that carry a credential, a cookie or the transfer itself. Each secret value the Runner read shows as ***.'

/** The warning on the review of a recording made in a production channel of `channels` (the install's list); null for any other channel. */
export const productionRecordingWarning = (channel: string | null, channels?: ReleaseChannels): string | null =>
  isProduction(channels, channel)
    ? `This recording was made by a run in ${channel}, a production channel: its answers are production's data, which may include customer data. Once it is in the draft, every viewer of the project reads it, and git keeps it after a commit. Add only what the test needs.`
    : null

/** Splits a text at each secret mark, so the review can show each as taken out. */
export const splitAtSecrets = (text: string): string[] => text.split(SECRET_MARK)
