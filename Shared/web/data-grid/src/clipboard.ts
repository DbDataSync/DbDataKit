/**
 * The cells of text copied from a spreadsheet. Excel, LibreOffice and Google Sheets put a range on the clipboard as tab-separated text: a tab
 * between cells, a line break (CRLF or LF) between rows, one line break at the end, and a cell that holds a tab, a line break or a quote in double
 * quotes with its quotes doubled. Text with no tab and no line break is one cell.
 */
export function parseClipboard(text: string): string[][] {
  const rows: string[][] = []
  let row: string[] = []
  let cell = ''
  let i = 0
  // a quote opens a quoted cell only at the start of the cell, as the spreadsheets write it; elsewhere it is text
  let quoted = false
  while (i < text.length) {
    const ch = text[i]!
    if (quoted) {
      if (ch === '"' && text[i + 1] === '"') { cell += '"'; i += 2; continue }
      if (ch === '"') { quoted = false; i++; continue }
      cell += ch; i++; continue
    }
    if (ch === '"' && cell === '' && closesQuote(text, i)) { quoted = true; i++; continue }
    if (ch === '\t') { row.push(cell); cell = ''; i++; continue }
    if (ch === '\r' || ch === '\n') {
      row.push(cell); rows.push(row); row = []; cell = ''
      i += ch === '\r' && text[i + 1] === '\n' ? 2 : 1
      continue
    }
    cell += ch; i++
  }
  if (cell !== '' || row.length > 0) { row.push(cell); rows.push(row) }
  return rows
}

/** Whether the quote at `at` starts a quoted cell: its closing quote is followed by a tab, a line break or the end, as a spreadsheet writes one. */
function closesQuote(text: string, at: number): boolean {
  for (let i = at + 1; i < text.length; i++) {
    if (text[i] !== '"') continue
    if (text[i + 1] === '"') { i++; continue }
    const next = text[i + 1]
    return next === undefined || next === '\t' || next === '\r' || next === '\n'
  }
  return false
}

/** Cells as tab-separated text a spreadsheet takes: the reverse of `parseClipboard`. NULL is an empty cell. */
export function toClipboard(rows: readonly (readonly (string | null)[])[]): string {
  const cell = (v: string | null) => (v === null ? '' : /[\t\r\n"]/.test(v) ? `"${v.replace(/"/g, '""')}"` : v)
  return rows.map((r) => r.map(cell).join('\t')).join('\r\n') + (rows.length ? '\r\n' : '')
}

/** Whether a pasted range is a single cell (text with no tab and no line break): a paste the input takes as typed text. */
export const isRange = (text: string) => /[\t\r\n]/.test(text.replace(/\r?\n$/, ''))

/** Whether the first pasted row is the spreadsheet's header: every cell names, in any case, the column it lands on. */
export function isHeader(first: readonly string[], columns: readonly { name: string; title?: string | null }[], at = 0): boolean {
  if (first.length === 0) return false
  return first.every((cell, i) => {
    const column = columns[at + i]
    const t = cell.trim().toLowerCase()
    return !!column && (t === column.name.toLowerCase() || (!!column.title && t === column.title.toLowerCase()))
  })
}
