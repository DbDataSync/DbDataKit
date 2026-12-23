/** The words of a failure and its id, as everyone who reads it sees them: the words, then "(failure <id>)". */
export const failureText = (words: string, id?: string | null): string => (id ? `${words} (failure ${id})` : words)
