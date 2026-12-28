import type { ReactNode } from 'react'
import type { ReleaseChannels } from '../channels'
import { productionRecordingWarning, RECORDING_LEFT_OUT, SECRET_MARK, splitAtSecrets, type ReviewedRecording } from './recordingReview'

const bodyStyle = { maxHeight: 320, overflow: 'auto', whiteSpace: 'pre-wrap', wordBreak: 'break-word' } as const

/** A text with each secret the Runner took out marked as such. */
function Redacted({ text }: { text: string }) {
  const parts = splitAtSecrets(text)
  return (
    <>
      {parts.map((part, i) => (
        <span key={i}>
          {part}
          {i < parts.length - 1 && <mark title="A secret value the Runner read, taken out" data-testid="recording-review-secret">{SECRET_MARK}</mark>}
        </span>
      ))}
    </>
  )
}

export interface RecordingReviewProps {
  recording: ReviewedRecording
  /** The channel of the run that made it, when the caller knows it (the run's page); the review warns when this or the file's own `channel` is production. */
  channel?: string | null
  /** The install's channels list (`useReleaseChannels()`), which says which channels are production. */
  channels?: ReleaseChannels
  /** What the person does once they have read it (the path and Add, or an approval's buttons), shown under the last exchange. */
  children?: ReactNode
}

/**
 * Every request and answer of a recording, as the person adding it to a draft reads them before they add it: each request's method and address, each answer's status, kept headers and body, with what
 * the Runner took out shown as such, and a warning for a recording of production. The actions come last, under what they act on.
 * Design: docs/integrations.md#recordings-of-a-run
 */
export function RecordingReview({ recording, channel, channels, children }: RecordingReviewProps) {
  const warning = productionRecordingWarning(recording.channel, channels) ?? productionRecordingWarning(channel ?? null, channels)
  return (
    <div className="card" style={{ marginTop: 8 }} data-testid="recording-review" data-exchanges={recording.exchanges.length}>
      <div className="card-head"><span className="card-title">Review the recording: {recording.exchanges.length} {recording.exchanges.length === 1 ? 'request' : 'requests'}</span></div>
      <div className="card-body">
        {warning && <div className="banner" role="alert" data-testid="recording-review-production"><span className="mark">!</span><span>{warning}</span></div>}
        <div className="hint" data-testid="recording-review-left-out">{RECORDING_LEFT_OUT}</div>
        {recording.endpoint && <div className="hint">Connection: <span className="mono">{recording.endpoint}</span></div>}
        <ol style={{ paddingLeft: 18, marginTop: 8 }}>
          {recording.exchanges.map((e, i) => (
            <li key={i} style={{ marginBottom: 10 }} data-testid="recording-review-exchange">
              <div className="mono" data-testid="recording-review-request"><strong>{e.method}</strong> <Redacted text={e.url} /></div>
              {e.requestBody === null
                ? <div className="hint">Request headers and body: not kept.</div>
                : <pre className="mono" style={bodyStyle} data-testid="recording-review-request-body"><Redacted text={e.requestBody} /></pre>}
              <div className="mono" data-testid="recording-review-status">Answer {e.status}</div>
              {e.headers.length > 0 && (
                <table className="mono" style={{ fontSize: 12 }} data-testid="recording-review-headers">
                  <tbody>{e.headers.map(([name, value]) => <tr key={name}><td style={{ paddingRight: 10 }}>{name}</td><td><Redacted text={value} /></td></tr>)}</tbody>
                </table>
              )}
              {e.body === null
                ? <div className="hint">No body.</div>
                : e.binary
                  ? <div className="hint" data-testid="recording-review-binary">{e.body}</div>
                  : <pre className="mono" style={bodyStyle} data-testid="recording-review-body"><Redacted text={e.body} /></pre>}
            </li>
          ))}
        </ol>
        {children}
      </div>
    </div>
  )
}
