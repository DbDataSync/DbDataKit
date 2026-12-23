import { expect, type APIRequestContext } from '@playwright/test'
import { execFileSync } from 'node:child_process'
import path from 'node:path'
import { fileURLToPath } from 'node:url'

// Servers join the stories' console the way an installer joins one: `setup invite` on the console's folder makes a single-use join token and prints the
// `pair` command, and the server's own `pair` writes the request into its folder, so the server joins as it starts. Design: docs/install.md#joining-the-console

const repoRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '../../..')
const consoleDll = path.join(repoRoot, 'DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll')

/** The console a server joins: its folder, the address people open it at and the address of its listener for peers. */
export interface JoinedConsole { folder: string; url: string; peers: string }

/** The group a story's server joins: its name in lower case, a hyphen for each run of other characters. Each server has a state of its own, so a group of its own. */
export const groupOf = (name: string) => name.toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-|-$/g, '')

/**
 * Writes the join request of a server that has not started yet: it joins `console` at its next start, listed under `name` in a group of its own
 * (`groupOf(name)`), with `roles` as the console's ceiling on it. `setup invite` works before the console's first start too (it makes the suite's root then).
 */
export function joinAtStart(console: JoinedConsole, product: 'runner' | 'workspace' | 'gateway', dll: string, directory: string, name: string, roles: string) {
  const made = execFileSync('dotnet', ['exec', consoleDll, 'setup', 'invite', product, '--group', groupOf(name), '--role', roles, '--minutes', '120', '--url', console.url, '--peers-url', console.peers, '--repo', console.folder], { encoding: 'utf8' })
  const command = /\S+ pair (--host \S+ --token \S+ --suite-root \S+)/.exec(made)
  if (!command) throw new Error(`setup invite printed no pair command:\n${made}`)
  execFileSync('dotnet', ['exec', dll, 'pair', ...command[1].split(' '), '--name', name, '--repo', directory, '--no-restart'], { encoding: 'utf8' })
}

/** The console's id of the server it lists under `name`, once that server has joined (it joins as it starts). */
export async function joinedServer(request: APIRequestContext, name: string): Promise<string> {
  const find = async () => ((await (await request.get('/api/instances')).json()) as { id: string; name: string }[]).find((s) => s.name === name)?.id
  await expect.poll(find, { timeout: 60_000, message: `the console does not list ${name}` }).toBeTruthy()
  return (await find())!
}
