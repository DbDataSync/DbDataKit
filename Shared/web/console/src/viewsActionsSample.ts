import type { ActionOutcome, ActionRequest, BatchOutcome, BatchRequest, FixtureBundle, RenderedWidget } from '@dbdatakit/visuals'

/**
 * The fixture source's sample of **actions** (plan 32 DBR53): a table of orders whose status is an icon that closes the order, a click on a row that deletes it and an action that asks for a status, with the outcomes a
 * Store gives (waiting for approval, a stale version, a rule refusal, applied) and the answers of a task the linked Runner group runs (its result within the wait, a run still going, a task the app's
 * manifest does not list) recorded, so the popup, its words and its outcomes can be seen and tried with no server. The Gateway's own dashboards run their actions on the
 * module (`POST .../actions/{link}`); this document and its recorded answers are the fixtures'.
 */
export const ACTIONS_SAMPLE = 'retail-order-actions'

const text = `schemaVersion: 1
kind: dashboard
title: Order actions
links:
  close-order:
    change: {model: orders, entity: orders, edit: {key: $orders.id, version: $orders.version}, set: {status: Closed}}
    confirm: {title: "Close order {{orders.number}}", show: [orders.customer], button: Close order}
  set-status:
    change: {model: orders, entity: orders, edit: {key: $orders.id, version: $orders.version}, set: {status: $ask.status}}
    ask: {status: {label: New status, choices: [Open, Held, Closed]}}
    confirm: {title: "Set order {{orders.number}} to {{ask.status}}", show: [orders.customer]}
  hold-order:
    change: {model: orders, entity: orders, edit: {key: $orders.id, version: $orders.version}, set: {status: Held}}
    confirm: {title: "Hold order {{orders.number}}"}
    stage: true
  drop-order:
    change: {model: orders, entity: orders, delete: {key: $orders.id, version: $orders.version}}
    confirm: {title: "Delete order {{orders.number}}", show: [orders.customer]}
  resend-invoice:
    task: {package: billing, task: resend-invoice, inputs: {order: $orders.number}}
    confirm: {title: "Resend the invoice of {{orders.number}}", show: [orders.customer], button: Resend}
  reprice:
    task: {package: pricing, task: reprice, inputs: {order: $orders.number}}
    confirm: {title: "Reprice {{orders.number}}", button: Reprice}
widgets:
  orders:
    type: table
    title: Orders
    encodings:
      columns:
        - {field: orders.id, label: Id}
        - {field: orders.version, label: Version}
        - {field: orders.number, label: Order}
        - {field: orders.customer, label: Customer}
        - {field: orders.status, label: Status, display: icon, icons: {Open: circle, Closed: check}, link: close-order}
        - {field: orders.hold, label: Hold, display: icon, icons: {hold: pause}, link: hold-order}
        - {field: orders.invoice, label: Invoice, display: icon, icons: {invoice: bell}, link: resend-invoice}
        - {field: orders.price, label: Price, display: icon, icons: {price: tag}, link: reprice}
    query: {model: retail_sales, limit: 100}
    on_click: drop-order
layouts:
  - name: desk
    type: reflow
    default: true
    grid: {columns: 12, rows: 6}
    tiles:
      - {widget: orders, x: 0, y: 0, w: 12, h: 6}
`

const cell = (v: string | number, extra: Record<string, unknown> = {}) => ({ v, text: String(v), ...extra })
// the invoice link is drawn only on the rows the person's access rules give it (here SO-1004 has none: its invoice is not the person's to send)
const order = (id: number, version: number, number: string, customer: string, status: string, invoice = true) => ({
  cells: [cell(id), cell(version), cell(number), cell(customer), cell(status, { icon: status === 'Closed' ? 'check' : 'circle', link: 'close-order' }), cell('hold', { icon: 'pause', link: 'hold-order' }),
    invoice ? cell('invoice', { icon: 'bell', link: 'resend-invoice' }) : cell(''), cell('price', { icon: 'tag', link: 'reprice' })],
})

const table: RenderedWidget = {
  type: 'table',
  columns: [{ field: 'orders.id', label: 'Id' }, { field: 'orders.version', label: 'Version' }, { field: 'orders.number', label: 'Order' }, { field: 'orders.customer', label: 'Customer' }, { field: 'orders.status', label: 'Status' }, { field: 'orders.hold', label: 'Hold' },
    { field: 'orders.invoice', label: 'Invoice' }, { field: 'orders.price', label: 'Price' }],
  rows: [order(1001, 3, 'SO-1001', 'Acme', 'Open'), order(1002, 1, 'SO-1002', 'Initech', 'Open'), order(1003, 5, 'SO-1003', 'Globex', 'Open'), order(1004, 2, 'SO-1004', 'Umbrella', 'Held', false)],
} as RenderedWidget

const number = (request: ActionRequest) => String(request.row['orders.number'] ?? '')

/** What a Store would answer, by the order: SO-1001 waits for approval, SO-1002's version is stale, SO-1003 breaks a rule, the others apply. */
function answer(request: ActionRequest): ActionOutcome {
  switch (number(request)) {
    case 'SO-1001': return { status: 'waiting', requestId: 'cr-7' }
    case 'SO-1002': return { status: 'conflict', message: 'The row was changed by someone else (it is now version 4): reload and try again.' }
    case 'SO-1003': return { status: 'refused', message: 'The change breaks the model\'s rules, so nothing was written.', violations: [{ rule: 'allowed', attribute: 'status', message: 'An order with an unpaid invoice cannot be closed.' }] }
    default: return { status: 'applied' }
  }
}

/**
 * What the linked Runner group answers to a task, through the Gateway's outbox: SO-1001's invoice is sent within the wait, SO-1002's is still running when the answer comes (its run is checked again), and the others are
 * queued while the Runner group is away.
 */
function taskAnswer(request: ActionRequest): ActionOutcome {
  switch (number(request)) {
    case 'SO-1001': return { status: 'applied', message: 'The task billing/prod/resend-invoice finished: succeeded.' }
    case 'SO-1002': return { status: 'started', runId: '6f1c2a7e-0d4b-8c3e-9a51-2b7d4e6f8a10', message: 'The task billing/prod/resend-invoice is running.' }
    default: return { status: 'started', runId: '0b9e4c1d-7a2f-8e65-b3c4-5d6e7f8a9b0c', message: 'The Runner group eu cannot be reached now; the task billing/prod/resend-invoice runs when it is back. If it has not started within an hour, it is not run.' }
  }
}

/** Checking a started run again: running at the first check, finished at the next. */
const taskRun = (runId: string, checks: number): ActionOutcome => checks < 2
  ? { status: 'started', runId, message: 'The task billing/prod/resend-invoice is running.' }
  : { status: 'applied', message: 'The task billing/prod/resend-invoice finished: succeeded.' }

/** A task the app's manifest does not list: the Gateway refuses it before the Runner group is asked. */
const notListed: ActionOutcome = { status: 'denied', message: 'The app \'sales-portal\' may not start the task `pricing/reprice`: its manifest does not list it under `runner`.' }

/** What a Store would answer to a set: the line of SO-1003 breaks a rule, and none of the set is made; otherwise all of it applies together. */
function batchAnswer(request: BatchRequest): BatchOutcome {
  const bad = request.lines.findIndex((l) => l.row['orders.number'] === 'SO-1003')
  if (bad >= 0) return { status: 'refused', message: 'The changes break the model\'s rules, so none of them was made.', problems: [{ line: bad, rule: 'allowed', attribute: 'status', message: 'An order with an unpaid invoice cannot be held.' }] }
  return { status: 'applied', count: request.lines.length }
}

/** What the console's fixture bundle adds: the document, its recorded table and the answers of its actions. */
export const actionsSample: Required<Pick<FixtureBundle, 'documents' | 'results' | 'actions' | 'batches'>> = {
  documents: { [`dashboard/${ACTIONS_SAMPLE}`]: text },
  results: { [`dashboard/${ACTIONS_SAMPLE}`]: { orders: table } },
  batches: { [`dashboard/${ACTIONS_SAMPLE}`]: { forecast: { will: 'apply' }, outcome: batchAnswer } },
  actions: {
    [`dashboard/${ACTIONS_SAMPLE}`]: {
      'close-order': { forecast: { will: 'wait', note: 'This will wait for approval by the sales owner: it is kept as a change request and applied when it is approved.' }, outcome: answer },
      'set-status': { forecast: { will: 'apply' }, outcome: answer },
      'drop-order': { forecast: { will: 'apply' }, outcome: answer },
      'resend-invoice': { forecast: { will: 'run', note: 'The task runs now on the linked Runner group, in your name. The answer comes within 10 seconds, or this says where the run is.' }, outcome: taskAnswer, run: taskRun },
      'reprice': { forecast: { will: 'run', note: 'The app \'sales-portal\' may not start the task `pricing/reprice`: its manifest does not list it under `runner`.' }, outcome: notListed },
    },
  },
}
