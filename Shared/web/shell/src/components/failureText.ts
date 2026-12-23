/** The words of a failure and its id, as everyone who reads it sees them: the words, then "(failure <id>)". */
export const failureText = (words: string, id?: string | null): string => (id ? `${words} (failure ${id})` : words)

/**
 * The id of the failure an error names: the `failure` a service answers beside its words (`{"error": "... (failure 7f3a...)", "failure": "7f3a..."}`), or the id in the words themselves; null when
 * it names none.
 */
export function failureIdOf(error: unknown): string | null {
  const body = (error as { body?: unknown } | null)?.body
  if (body && typeof body === 'object' && typeof (body as { failure?: unknown }).failure === 'string') return (body as { failure: string }).failure
  const message = error instanceof Error ? error.message : typeof error === 'string' ? error : ''
  return /\(failure ([0-9a-f]{16,64})\)/.exec(message)?.[1] ?? null
}
