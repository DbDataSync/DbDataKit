/** The kinds a publisher can send to a gateway, each with its own signature requirement (the serving kinds and the views'). */
import { DEFINITION_KIND } from '@dbdatakit/shell'
export const TRUST_KINDS = [
  DEFINITION_KIND.semanticModel, DEFINITION_KIND.dataSource, DEFINITION_KIND.entityModel, DEFINITION_KIND.app, DEFINITION_KIND.appInstance,
  DEFINITION_KIND.appNavigation, DEFINITION_KIND.appApproval, DEFINITION_KIND.dashboard, DEFINITION_KIND.report,
] as const

/** What the mode of the group means for signatures. */
export function groupModeText(testGroup: boolean): string {
  return testGroup
    ? 'Signatures are optional here unless an administrator requires them for a kind: use it for a group where people try things out. Signed versions are still checked.'
    : 'Signatures are required for every kind unless an administrator made them optional for it: an unsigned version is refused and the version that serves stays.'
}
