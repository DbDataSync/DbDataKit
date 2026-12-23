import { useEffect, useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { ErrorBanner, useIsAdmin } from '@dbdatakit/shell'
import { consoleApi, type TrustPolicyText } from '../api'
import { ConsoleShell } from '../ConsoleShell'

const policyKey = ['trust', 'policy'] as const

export interface TrustPolicyViewProps {
  policy: TrustPolicyText
  text: string
  isAdmin: boolean
  saving: boolean
  saved: boolean
  failure: string | null
  onChange: (text: string) => void
  onSave: () => void
}

/**
 * The trust policy as text: which trusted suite peers may call which services and areas, read which proxy sources and which secrets. The console
 * saves it only when it reads as a policy (the answer names the line that is wrong), commits it to its configuration repository and publishes it to
 * every peer at once. Without hooks, so a test renders it as it is.
 */
export function TrustPolicyView({ policy, text, isAdmin, saving, saved, failure, onChange, onSave }: TrustPolicyViewProps) {
  return (
    <div className="card" data-testid="trust-policy-card">
      <div className="card-head"><span className="card-title mono">{policy.file}</span>{policy.sequence !== null && <span className="hint" data-testid="trust-policy-sequence"> published as number {policy.sequence}</span>}</div>
      <div className="card-body">
        {policy.problem && <div data-tone="warn" data-testid="trust-policy-problem">The file does not read, so the peers keep the policy last published: {policy.problem}</div>}
        {failure && <div data-tone="bad" data-testid="trust-policy-failure">Not saved: {failure}</div>}
        <textarea className="input mono" rows={24} value={text} readOnly={!isAdmin} onChange={(e) => onChange(e.target.value)} data-testid="trust-policy-text" style={{ width: '100%' }} />
        {isAdmin
          ? <button type="button" className="btn btn-primary" disabled={saving || text === policy.yaml} onClick={onSave} data-testid="trust-policy-save">{saving ? 'Saving…' : 'Save and publish'}</button>
          : <div className="hint" data-testid="trust-policy-read-only">An administrator changes the policy.</div>}
        {saved && <div className="hint" data-testid="trust-policy-saved">Saved; every trusted suite peer takes it within a minute.</div>}
      </div>
    </div>
  )
}

/** The console's Trust policy screen. */
export function TrustPolicyPage() {
  const isAdmin = useIsAdmin()
  const queryClient = useQueryClient()
  const policy = useQuery({ queryKey: policyKey, queryFn: consoleApi.trustPolicy.get })
  const [text, setText] = useState<string | null>(null)
  useEffect(() => { if (policy.data && text === null) setText(policy.data.yaml) }, [policy.data, text])
  const save = useMutation({
    mutationFn: () => consoleApi.trustPolicy.save(text ?? ''),
    onSuccess: async () => { await queryClient.invalidateQueries({ queryKey: policyKey }); setText(null) },
  })
  const failure = save.error ? save.error.message : null
  return (
    <ConsoleShell crumbs={[{ label: 'Servers', to: '/instances' }, { label: 'Trust policy', heading: true }]}>
      <div className="pane" data-testid="trust-policy-page">
        <div className="page-head">
          <h1 className="page-title">Trust policy</h1>
          <span className="page-note">Which trusted suite peers may call which services and areas, and read which proxy sources and secrets. The console and calls to the console need no rule.</span>
        </div>
        <ErrorBanner error={policy.error} />
        {policy.data && text !== null && (
          <TrustPolicyView policy={policy.data} text={text} isAdmin={isAdmin} saving={save.isPending} saved={save.isSuccess && text === null}
            failure={failure} onChange={(t) => { setText(t); save.reset() }} onSave={() => save.mutate()} />
        )}
      </div>
    </ConsoleShell>
  )
}
