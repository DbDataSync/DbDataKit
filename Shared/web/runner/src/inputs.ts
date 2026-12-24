/** The `name=value` lines of the run-now box as the inputs of a run: the first line that is not one is named, nothing is sent half-read. A name is given once. */
export function parseInputs(text: string): { inputs: Record<string, string>; problem: string | null } {
  const inputs: Record<string, string> = {}
  for (const raw of text.split(/\r?\n/)) {
    const line = raw.trim()
    if (line === '') continue
    const eq = line.indexOf('=')
    if (eq <= 0) return { inputs: {}, problem: `"${line}" is not name=value.` }
    const name = line.slice(0, eq).trim()
    if (!/^[A-Za-z_][A-Za-z0-9_.-]*$/.test(name)) return { inputs: {}, problem: `"${name}" is not an input name.` }
    if (name in inputs) return { inputs: {}, problem: `"${name}" is given twice.` }
    inputs[name] = line.slice(eq + 1).trim()
  }
  return { inputs, problem: null }
}
