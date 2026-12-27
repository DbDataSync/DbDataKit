import { useState } from 'react'
import { useMutation, useQuery } from '@tanstack/react-query'
import { ErrorBanner, readRecording, RecordingReview, useIsAdmin, useReleaseChannels, type ReleaseChannels, type ReviewedRecording } from '@dbdatakit/shell'
import { runnerApi, type RunRecord } from '../api'
import { workspaceOriginOf, type WorkspaceOrigin } from '../origin'
import { addRecordingToDraft, draftFileLimit, recordingPath, recordingPathProblem, recordingText, recordingTooLarge, type RunRecording } from '../recordings'

/** A slot's recording open for review: the file as read, which Add sends, and the exchanges the person reads. */
export interface OpenReview {
  slot: string
  text: string
  recording: ReviewedRecording
}

export interface RunRecordingsViewProps {
  recordings: RunRecording[]
  /** The channel the run was in; a recording of a production channel is reviewed under a warning. */
  channel: string
  /** The install's channels list, which says which channels are production; undefined until it arrives. */
  channels?: ReleaseChannels
  /** The draft the run's version was published from, which a recording is added to; null when the version names none. */
  origin: WorkspaceOrigin | null
  /** Whether the person may read a recording's content: the runner's operator role, which the server checks again. */
  canRead: boolean
  /** The size a file of the draft may be, from the Workspace; null until it is known. A larger recording is offered for Download only. */
  maxDraftBytes: number | null
  /** The path in the draft each slot's recording goes to, as the person edits it. */
  paths: Record<string, string>
  /** The recording open for review, or null. */
  review: OpenReview | null
  /** The slot whose recording is being read for review, or null. */
  opening: string | null
  busySlot: string | null
  /** What the last add did, in words. */
  added: string | null
  failure: unknown
  onPath: (slot: string, path: string) => void
  onReview: (slot: string) => void
  onCloseReview: () => void
  onAdd: (slot: string) => void
  onDownload: (slot: string) => void
}

/**
 * What a recorded run kept of each HTTP slot. **Review** opens a slot's recording, every request and answer, and only there is it added to the tests of the draft its version came from: the person
 * reads what goes into the draft before they press Add. Hook-free so a test can draw it and press its buttons.
 * Design: docs/integrations.md#recordings-of-a-run
 */
export function RunRecordingsView(p: RunRecordingsViewProps) {
  if (p.recordings.length === 0) return null
  return (
    <div className="card" style={{ marginTop: 10 }} data-testid="runner-run-recordings">
      <div className="card-head"><span className="card-title">HTTP recordings</span></div>
      <div className="card-body">
        <ErrorBanner error={p.failure} />
        <div className="hint">
          {p.origin
            ? <>Each slot&apos;s requests and answers, without secrets or sign-in headers. Review one, then add it to the tests of the draft <span className="mono">{p.origin.workspace}</span> of project <span className="mono">{p.origin.project}</span>, where a test replays it with no live system. It is not committed until you commit the draft.</>
            : <>Each slot&apos;s requests and answers, without secrets or sign-in headers. This version names no Workspace draft, so review a recording, download it and add it to the project&apos;s tests yourself.</>}
        </div>
        {!p.canRead && <div className="hint" data-testid="runner-run-recordings-why">A recording holds what the API answered, so reading it needs the operator role on this runner.</div>}
        {p.recordings.map((r) => {
          const path = p.paths[r.slot] ?? recordingPath(r.slot)
          const problem = recordingPathProblem(path)
          const tooLarge = recordingTooLarge(r, p.maxDraftBytes)
          const open = p.review?.slot === r.slot ? p.review : null
          return (
            <div key={r.slot} style={{ marginTop: 6 }} data-testid="runner-run-recording" data-slot={r.slot}>
              <div className="row" style={{ gap: 10, flexWrap: 'wrap' }}>
                <span className="mono" style={{ minWidth: 110 }}>{r.slot}</span>
                <span className="hint">{recordingText(r)}</span>
                {open
                  ? <button type="button" className="btn btn-sm" onClick={p.onCloseReview} data-testid="runner-run-recording-close">Close the review</button>
                  : <button type="button" className="btn btn-sm" disabled={!p.canRead || p.opening !== null} onClick={() => p.onReview(r.slot)} data-testid="runner-run-recording-review">{p.opening === r.slot ? 'Reading…' : 'Review'}</button>}
                <button type="button" className="btn btn-sm" disabled={!p.canRead} onClick={() => p.onDownload(r.slot)} data-testid="runner-run-recording-download">Download</button>
                {p.origin && tooLarge && <span className="hint" data-testid="runner-run-recording-too-large">{tooLarge}</span>}
              </div>
              {open && (
                <RecordingReview recording={open.recording} channel={p.channel} channels={p.channels}>
                  {p.origin && !tooLarge && <div className="row" style={{ gap: 10, flexWrap: 'wrap' }}>
                    <input className="input mono" value={path} onChange={(e) => p.onPath(r.slot, e.target.value)} aria-label={`Path of the ${r.slot} recording in the draft`} data-testid="runner-run-recording-path" style={{ minWidth: 260 }} />
                    <button type="button" className="btn btn-sm btn-primary" disabled={problem !== null || p.busySlot !== null} onClick={() => p.onAdd(r.slot)} data-testid="runner-run-recording-add">Add to the draft&apos;s tests</button>
                    {problem && <span className="hint" data-testid="runner-run-recording-path-why">{problem}</span>}
                  </div>}
                </RecordingReview>
              )}
            </div>
          )
        })}
        {p.added && <div className="hint" style={{ marginTop: 6 }} data-testid="runner-run-recording-added">{p.added}</div>}
      </div>
    </div>
  )
}

function save(name: string, text: string) {
  const url = URL.createObjectURL(new Blob([text], { type: 'application/json' }))
  const link = document.createElement('a')
  link.href = url
  link.download = name
  link.click()
  URL.revokeObjectURL(url)
}

/** The run's recordings, read when its detail opens; the draft comes from the note of the version the run ran. The file Add sends is the one the person reviewed. */
export function RunRecordings({ run }: { run: RunRecord }) {
  const canRead = useIsAdmin()
  const channels = useReleaseChannels()
  const recordings = useQuery({ queryKey: ['runner', 'http-recordings', run.id], queryFn: () => runnerApi.httpRecordings(run.id), retry: false })
  const definition = useQuery({ queryKey: ['runner', 'definition', run.package], queryFn: () => runnerApi.definition(run.package), retry: false, enabled: (recordings.data?.length ?? 0) > 0 })
  const version = definition.data?.versions.find((v) => String(v.version) === String(run.package_version))
  const origin = workspaceOriginOf(version?.note)
  const limit = useQuery({ queryKey: ['runner', 'draft-file-limit', origin?.instance, origin?.project, origin?.workspace], queryFn: () => draftFileLimit(origin!), retry: false, enabled: origin !== null })
  const [paths, setPaths] = useState<Record<string, string>>({})
  const [added, setAdded] = useState<string | null>(null)
  const [review, setReview] = useState<OpenReview | null>(null)
  const open = useMutation({
    mutationFn: async (slot: string): Promise<OpenReview> => {
      const text = await runnerApi.httpRecording(run.id, slot)
      const recording = readRecording(text)
      if (!recording) throw new Error(`The recording of ${slot} does not read as an http-recording/1 file.`)
      return { slot, text, recording }
    },
    onSuccess: setReview,
  })
  const add = useMutation({
    mutationFn: (slot: string) => addRecordingToDraft(origin!, paths[slot] ?? recordingPath(slot), review!.text),
    onSuccess: (written) => { setReview(null); setAdded(`${written.created ? 'Added' : 'Replaced'} ${written.path} in the draft (${written.size} bytes). It is not committed: review and commit it from the draft's Changes.`) },
  })
  const download = useMutation({
    mutationFn: async (slot: string) => save(`${run.task}-${slot}.json`, await runnerApi.httpRecording(run.id, slot)),
  })
  return (
    <RunRecordingsView
      recordings={recordings.data ?? []} channel={run.channel} channels={channels} origin={origin} canRead={canRead} maxDraftBytes={limit.data ?? null} paths={paths}
      review={review} opening={open.isPending ? (open.variables ?? null) : null} busySlot={add.isPending ? (add.variables ?? null) : null}
      added={added} failure={recordings.error ?? open.error ?? add.error ?? download.error}
      onPath={(slot, path) => { setPaths({ ...paths, [slot]: path }); setAdded(null); add.reset() }}
      onReview={(slot) => { setAdded(null); add.reset(); open.mutate(slot) }}
      onCloseReview={() => setReview(null)}
      onAdd={(slot) => { setAdded(null); add.mutate(slot) }}
      onDownload={(slot) => download.mutate(slot)}
    />
  )
}
