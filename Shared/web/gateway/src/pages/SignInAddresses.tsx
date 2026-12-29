import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { ApiError, ErrorBanner, request } from '@dbdatakit/shell'
import { isConsoleHome, signInAddresses, type ConsoleHome, type HomeClient, type SignInAddresses } from '../signInAddresses'
import type { SignInElsewhere } from '../types'

/** The home's admin API on the Gateway that serves it, through the console's relay: not this module's server. */
const clientsAt = (home: ConsoleHome) => `/relay/${encodeURIComponent(home.server)}/api/v1/identity/clients`

async function consoleHome(): Promise<ConsoleHome | null> {
  try { return await request<ConsoleHome>('/api/identity/home') }
  catch (e) { if (e instanceof ApiError && e.status === 404) return null; throw e }
}

/** Says that a home of another group gives the apps no token and no data; nothing for the group's own home. */
export function OtherGroupHomeWarning({ sign }: { sign: SignInElsewhere }) {
  if (!sign.other_group) return null
  return <div className="banner warn" role="status" data-testid="apps-home-other-group"><span className="mark">!</span><span>The identity home at <span className="mono">{sign.home}</span> is not this Gateway group's own. People can sign in there, but no app here gets a token or data: app tokens come only from the identity home in this Gateway's group. Change <span className="mono">apps.home.authority</span> in <span className="mono">server.yaml</span> to use it.</span></div>
}

export function SignInAddressesView({ sign, state, busy, onAdd }: { sign: SignInElsewhere; state: SignInAddresses; busy: boolean; onAdd: (urls: string[]) => void }) {
  const missing = state.checked ? state.missing : []
  return (
    <div data-testid="sign-in-addresses">
      <p className="hint" style={{ margin: '0 0 6px' }}>This Gateway signs people in through the identity home at <span className="mono">{sign.home}</span>, with the client <span className="mono">{sign.client_id}</span>. A person can sign in at a bound name only when that client lists the name's return address among its redirect addresses.</p>
      {!state.checked && <div className="banner warn" role="status" data-testid="sign-in-addresses-unchecked"><span className="mark">!</span><span>{state.reason} Check that each address below is on the client, or add it there with <span className="mono">dbdatakit-gateway identity client-redirect-add --client {sign.client_id} --redirect &lt;address&gt;</span>.</span></div>}
      {missing.length > 0 && <div className="banner warn" role="status" data-testid="sign-in-addresses-missing"><span className="mark">!</span><span>{missing.length === 1 ? 'One return address is' : `${missing.length} return addresses are`} missing at the identity home. Until it is added, nobody can sign in at the name.</span></div>}
      {state.rows.map((r) => (
        <div key={r.url} className="row" style={{ gap: 8, marginBottom: 4, flexWrap: 'wrap' }} data-testid={`sign-in-address-${r.name}`}>
          <span className="mono" data-testid="sign-in-address-url">{r.url}</span>
          {state.checked && <span className="hint" data-testid="sign-in-address-state">{r.registered ? 'registered' : 'missing'}</span>}
        </div>
      ))}
      {missing.length > 0 && <button type="button" className="btn sm" disabled={busy} onClick={() => onAdd(missing)} data-testid="sign-in-addresses-add">Add at the identity home</button>}
    </div>
  )
}

/** The return addresses of the bound names, checked against the home's client through the console; the home's own role rules decide who may read and add. */
export function SignInAddressesCard({ sign }: { sign: SignInElsewhere }) {
  const client = useQueryClient()
  const home = useQuery({ queryKey: ['console-identity-home'], queryFn: consoleHome, retry: false })
  const readable = home.data !== undefined && isConsoleHome(sign, home.data)
  const clients = useQuery({
    queryKey: ['identity-home-clients', home.data?.server], enabled: readable, retry: false, refetchInterval: 10_000,
    queryFn: () => request<{ clients: HomeClient[] }>(clientsAt(home.data!)).then((r) => r.clients),
  })
  const add = useMutation({
    mutationFn: (urls: string[]) => request<void>(`${clientsAt(home.data!)}/${encodeURIComponent(sign.client_id)}/redirect-uris`, { method: 'POST', body: JSON.stringify({ redirect_uris: urls }) }),
    onSuccess: () => client.invalidateQueries({ queryKey: ['identity-home-clients'] }),
  })
  const failure = home.error ?? clients.error
  if (home.isLoading) return null
  const state = signInAddresses(sign, home.data ?? null, clients.data ?? null, failure instanceof Error ? failure.message : null)
  return (
    <>
      <ErrorBanner error={add.error} />
      <SignInAddressesView sign={sign} state={state} busy={add.isPending} onAdd={(urls) => add.mutate(urls)} />
    </>
  )
}
