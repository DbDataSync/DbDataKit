import { parseYaml, toYaml } from '@dbdatakit/shell'

/** The traits a verb or action may carry, as the policy file spells them, with what each one means for a person reading the form. */
export const TRAITS: { name: string; meaning: string }[] = [
  { name: 'reads-definitions', meaning: 'reads definitions, files, metadata or the tool\'s own state' },
  { name: 'reads-data', meaning: 'reads rows or values of someone\'s data' },
  { name: 'writes-definitions', meaning: 'writes definitions or files' },
  { name: 'writes-data', meaning: 'writes rows or values' },
  { name: 'changes-structure', meaning: 'changes the structure of a database or a deployment' },
  { name: 'deletes', meaning: 'deletes something a command cannot bring back' },
  { name: 'outward', meaning: 'sends something outside the suite' },
  { name: 'elevated', meaning: 'holds access the person does not' },
]

export type Setting = '' | 'ask' | 'ask-once' | 'do-not-ask'
export const SETTINGS: Setting[] = ['', 'ask', 'ask-once', 'do-not-ask']

export const settingLabel = (s: Setting): string => ({ '': 'no minimum', ask: 'ask every time', 'ask-once': 'ask once per conversation', 'do-not-ask': 'do not ask' })[s]

/** What a minimum means in a sentence. */
export const settingMeaning = (trait: string, s: Setting): string => {
  const what = TRAITS.find((t) => t.name === trait)?.meaning ?? trait
  return { '': `Nothing is required for a tool that ${what}: the tool's own default applies.`, ask: `A tool that ${what} always asks the person first, whatever an agent says.`, 'ask-once': `A tool that ${what} asks once per conversation, whatever an agent says.`, 'do-not-ask': `A tool that ${what} may run without asking (it can still be asked of by an agent or by name).` }[s]
}

export interface LimitForm { turns: string; toolCalls: string; tokens: string; cost: string }
export type DataRule = 'allow' | 'ask' | 'refuse'

export interface PolicyForm {
  minimums: Record<string, Setting>
  tools: { name: string; setting: Setting }[]
  conversation: LimitForm
  person: LimitForm
  install: LimitForm
  notifyAt: string
  /** The rule `match: { model-location: cloud }` of `data-rules:`: what the built-in agent on any cloud model provider may do with data. */
  cloudReadsData: DataRule
  /**
   * The other items of `data-rules:`, kept as they are so saving the form does not drop them. A `data-rules:` that is not a list (the earlier form) is kept
   * whole, so the server refuses it with its own message instead of the form dropping the rules.
   */
  agentDataRules: unknown[] | Record<string, unknown>
  /** A tenant-only install (`fallback: { cloud: refuse }`): a slot never falls through to a cloud provider. */
  tenantOnly: boolean
  /** Each kind of memory is on or off for every agent of the install (AG19). */
  memoryPerson: boolean
  memoryWork: boolean
  /** `evaluation:`, the minimum scores before a promotion, kept as it is: the agent's evaluation panel edits it, and saving the form does not drop it. */
  evaluation?: unknown
}

const noLimit = (): LimitForm => ({ turns: '', toolCalls: '', tokens: '', cost: '' })

export const emptyPolicy = (): PolicyForm => ({ minimums: {}, tools: [], conversation: noLimit(), person: noLimit(), install: noLimit(), notifyAt: '80', cloudReadsData: 'allow', agentDataRules: [], tenantOnly: false, memoryPerson: true, memoryWork: true })

type Dict = Record<string, unknown>
const asDict = (v: unknown): Dict => (v && typeof v === 'object' && !Array.isArray(v) ? (v as Dict) : {})
const text = (v: unknown): string => (v === undefined || v === null ? '' : String(v))

/** Whether an item of `data-rules:` is the one the cloud setting writes: `match: { model-location: cloud }` and only `reads-data` in its actions. */
export const isCloudRule = (item: unknown): boolean => {
  const match = asDict(asDict(item)['match'])
  const actions = asDict(asDict(item)['actions'])
  return Object.keys(match).length === 1 && match['model-location'] === 'cloud' && Object.keys(actions).length === 1 && actions['reads-data'] !== undefined
}

function readLimits(v: unknown): LimitForm {
  const d = asDict(v)
  return { turns: text(d['turns']), toolCalls: text(d['tool-calls']), tokens: text(d['tokens']), cost: text(d['cost']) }
}

/** The form for a policy file's text; null (with the parser's words) when the text is not YAML. */
export function policyFromYaml(yaml: string): { form: PolicyForm | null; errors: string[] } {
  const parsed = parseYaml(yaml)
  if (parsed.errors.length > 0) return { form: null, errors: parsed.errors }
  const root = asDict(parsed.value)
  const prompting = asDict(root['prompting'])
  const minimums: Record<string, Setting> = {}
  for (const [trait, setting] of Object.entries(asDict(prompting['minimums']))) minimums[trait] = text(setting) as Setting
  const tools = Object.entries(asDict(prompting['tools'])).map(([name, setting]) => ({ name, setting: text(setting) as Setting }))
  const limits = asDict(root['limits'])
  const dataRules = root['data-rules']
  const items = Array.isArray(dataRules) ? dataRules : []
  const cloud = items.find(isCloudRule)
  const agentDataRules = Array.isArray(dataRules) ? items.filter((item) => item !== cloud) : dataRules === undefined || dataRules === null ? [] : asDict(dataRules)
  const cloudReadsData = (text(asDict(asDict(cloud)['actions'])['reads-data']) || 'allow') as DataRule
  const memory = asDict(root['memory'])
  return {
    form: {
      minimums, tools, conversation: readLimits(limits['conversation']), person: readLimits(limits['person']), install: readLimits(limits['install']),
      notifyAt: limits['notify-at'] === undefined ? '80' : text(limits['notify-at']), cloudReadsData, agentDataRules,
      tenantOnly: text(asDict(root['fallback'])['cloud']) === 'refuse', memoryPerson: text(memory['person']) !== 'off', memoryWork: text(memory['work']) !== 'off',
      ...(root['evaluation'] === undefined || root['evaluation'] === null ? {} : { evaluation: root['evaluation'] }),
    },
    errors: [],
  }
}

function limitsOut(l: LimitForm): Dict | undefined {
  const out: Dict = {}
  const whole = (v: string) => (v.trim() === '' ? undefined : Number(v))
  if (whole(l.turns) !== undefined) out['turns'] = whole(l.turns)
  if (whole(l.toolCalls) !== undefined) out['tool-calls'] = whole(l.toolCalls)
  if (whole(l.tokens) !== undefined) out['tokens'] = whole(l.tokens)
  if (whole(l.cost) !== undefined) out['cost'] = whole(l.cost)
  return Object.keys(out).length > 0 ? out : undefined
}

/** The policy file the form makes (`agent-policy: 1`, then only what is set). The server reads it and says what it changes: the form never decides what is allowed. */
export function policyToYaml(form: PolicyForm): string {
  const root: Dict = { 'agent-policy': 1 }
  const minimums: Dict = {}
  for (const t of TRAITS) if (form.minimums[t.name]) minimums[t.name] = form.minimums[t.name]
  const tools: Dict = {}
  for (const t of form.tools) if (t.name.trim() && t.setting) tools[t.name.trim()] = t.setting
  if (Object.keys(minimums).length > 0 || Object.keys(tools).length > 0) {
    const prompting: Dict = {}
    if (Object.keys(minimums).length > 0) prompting['minimums'] = minimums
    if (Object.keys(tools).length > 0) prompting['tools'] = tools
    root['prompting'] = prompting
  }
  const limits: Dict = {}
  for (const [name, l] of [['conversation', form.conversation], ['person', form.person], ['install', form.install]] as const) {
    const out = limitsOut(l)
    if (out) limits[name] = out
  }
  if (form.notifyAt.trim() !== '' && form.notifyAt.trim() !== '80') limits['notify-at'] = Number(form.notifyAt)
  if (Object.keys(limits).length > 0) root['limits'] = limits
  if (form.tenantOnly) root['fallback'] = { cloud: 'refuse' }
  if (Array.isArray(form.agentDataRules)) {
    const dataRules: unknown[] = [...form.agentDataRules]
    if (form.cloudReadsData !== 'allow') dataRules.push({ match: { 'model-location': 'cloud' }, actions: { 'reads-data': form.cloudReadsData } })
    if (dataRules.length > 0) root['data-rules'] = dataRules
  } else if (Object.keys(form.agentDataRules).length > 0) root['data-rules'] = form.agentDataRules
  if (!form.memoryPerson || !form.memoryWork) {
    const memory: Dict = {}
    if (!form.memoryPerson) memory['person'] = 'off'
    if (!form.memoryWork) memory['work'] = 'off'
    root['memory'] = memory
  }
  if (form.evaluation !== undefined) root['evaluation'] = form.evaluation
  return toYaml(root) + '\n'
}

/** The keys a rule's `match` may name, in the order the rules screen shows them. */
export const RULE_MATCH_KEYS = ['channel', 'agent', 'model-provider', 'model-location'] as const
export type RuleMatchKey = (typeof RULE_MATCH_KEYS)[number]

/** A value of one key of a rule's `match`; empty when the rule does not name it. */
export const ruleMatch = (item: unknown, key: RuleMatchKey): string => text(asDict(asDict(item)['match'])[key])

/** What a rule does with a call that reads data (`actions.reads-data`); empty when it says nothing about it. */
export const ruleReadsData = (item: unknown): DataRule | '' => text(asDict(asDict(item)['actions'])['reads-data']) as DataRule | ''

/** The rule with one key of its `match` set, or removed when <code>value</code> is empty; the rule's other keys and actions are kept. */
export function withRuleMatch(item: unknown, key: RuleMatchKey, value: string): Dict {
  const rule = { ...asDict(item) }
  const match = { ...asDict(rule['match']) }
  if (value.trim() === '') delete match[key]
  else match[key] = value.trim()
  rule['match'] = match
  return rule
}

/** The rule with `actions.reads-data` set; its other actions are kept. */
export function withRuleReadsData(item: unknown, value: DataRule): Dict {
  const rule = { ...asDict(item) }
  rule['actions'] = { ...asDict(rule['actions']), 'reads-data': value }
  return rule
}

/** A new rule for the screen: it matches every agent until keys of its match are filled in, and refuses a call that reads data until another action is chosen. */
export const newRule = (): Dict => ({ match: {}, actions: { 'reads-data': 'refuse' } })

/** Whether a rule is exactly the one an MCP client's screen sets: `match: { agent: outside, model-provider: <connection> }`. */
export const isClientRule = (item: unknown, connection: string): boolean => {
  const match = asDict(asDict(item)['match'])
  return Object.keys(match).length === 2 && match['agent'] === 'outside' && match['model-provider'] === connection
}

/**
 * The form with the rule for every outside agent through <code>connection</code> set to <code>setting</code>: the rule
 * `match: { agent: outside, model-provider: <connection> }` is changed or added. A form whose `data-rules:` is not a list is returned unchanged.
 */
export function withClientRule(form: PolicyForm, connection: string, setting: DataRule): PolicyForm {
  if (!Array.isArray(form.agentDataRules)) return form
  const rules = [...form.agentDataRules]
  const at = rules.findIndex((r) => isClientRule(r, connection))
  const rule = withRuleReadsData(at >= 0 ? rules[at] : { match: { agent: 'outside', 'model-provider': connection } }, setting)
  if (at >= 0) rules[at] = rule
  else rules.push(rule)
  return { ...form, agentDataRules: rules }
}
