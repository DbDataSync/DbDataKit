import { useQuery } from '@tanstack/react-query'
import { deployApi } from '../deploys'

// The Runner's "reads production" warning on a screen that starts a run through the console: asked before the run of the Runner, which decides it from the
// channel's bindings, and shown again from the answer of the call that queued the run. Design: docs/channel-bindings.md#a-read-slot-reads-production-when-its-channel-leaves-it-unbound

/** A warning in the Runner's words. */
export function RunnerWarning({ text, testid }: { text: string; testid: string }) {
  return <div className="banner" role="alert" style={{ marginTop: 6, flexBasis: '100%' }} data-testid={testid}><span className="mark">!</span><span>{text}</span></div>
}

type ReadsProductionProps = { deploy: string | null | undefined; task: string; served?: boolean; testid: string }

/**
 * What a run of `task` of what `deploy` put on a Runner would read of production's data, shown beside the button that starts it: of the version the deploy staged, or with `served`
 * of the version its channel serves, the same choice the run is started with. Nothing is drawn without a deploy or when the run reads none; when the Runner cannot be asked, that is said.
 * The answer is read again each time the screen is opened.
 */
export function ReadsProduction(props: ReadsProductionProps) {
  return props.deploy && props.task !== '' ? <Asked {...props} deploy={props.deploy} /> : null
}

function Asked({ deploy, task, served = false, testid }: ReadsProductionProps & { deploy: string }) {
  const asked = useQuery({
    queryKey: ['console', 'production-read-warning', deploy, task, served],
    queryFn: () => deployApi.productionReadWarning(deploy, task, served),
    retry: false,
  })
  if (asked.error) return <div className="hint warn" style={{ flexBasis: '100%' }} data-testid={`${testid}-unknown`}>Whether a run of {task} reads production's data could not be asked of the Runner: {asked.error.message}</div>
  return asked.data ? <RunnerWarning text={asked.data} testid={testid} /> : null
}
