import { put, request } from '../api/http'

/** One Kerberos account a service keeps (`GET /api/v1/kerberos/accounts`): its description, never a key. */
export interface KerberosAccountItem {
  name: string
  account: string
  principal: string
  realm: string
  domain: string
  /** The KDCs entered; empty when they are found by DNS. */
  kdcs: string[]
  key_version: number
  encryption_types: string[]
  spns: string[]
  created: string
  created_by: string
  /** When the domain says the password expires, or null. */
  password_expires: string | null
}

/** `POST /api/v1/kerberos/accounts/{name}/check`: whether the stored key still signs in, in words. */
export interface KerberosCheckResult {
  ok: boolean
  message: string
  key_version: number
  domain_key_version: number | null
  password_expires: string | null
  kdc: string | null
}

/** What a person enters to make an account; the password is sent once and the service does not keep it. */
export interface KerberosAccountEntry {
  account: string
  domain: string
  password: string
  kdcs: string[]
  spns: string[]
}

/** The calls of a service's Kerberos accounts; every one is an administrator's. */
export interface KerberosAccountsApi {
  list: () => Promise<KerberosAccountItem[]>
  set: (name: string, entry: KerberosAccountEntry) => Promise<KerberosAccountItem>
  remove: (name: string) => Promise<unknown>
  check: (name: string) => Promise<KerberosCheckResult>
}

/** The calls as the Runner and the Gateway answer them, at `/api/v1/kerberos/accounts` of the server the page manages. */
export function kerberosAccountsApi(base = '/api/v1/kerberos/accounts'): KerberosAccountsApi {
  const one = (name: string) => `${base}/${encodeURIComponent(name)}`
  return {
    list: () => request<{ accounts: KerberosAccountItem[] }>(base).then((r) => r.accounts),
    set: (name, entry) => put<KerberosAccountItem>(one(name), entry),
    remove: (name) => request<{ name: string; removed: boolean }>(one(name), { method: 'DELETE' }),
    check: (name) => request<KerberosCheckResult>(`${one(name)}/check`, { method: 'POST' }),
  }
}

/** The form's fields as typed: KDCs and SPNs one per line or separated by commas. */
export interface KerberosAccountForm {
  name: string
  account: string
  domain: string
  password: string
  kdcs: string
  spns: string
}

export const emptyKerberosForm: KerberosAccountForm = { name: '', account: '', domain: '', password: '', kdcs: '', spns: '' }

/** The entries of a list field: one per line or separated by commas, blanks dropped. */
export function kerberosList(text: string): string[] {
  return text.split(/[\n,]/).map((s) => s.trim()).filter((s) => s.length > 0)
}

/** What still stops the form from being sent, in words, or null when it can be. The service checks the names themselves. */
export function kerberosFormProblem(form: KerberosAccountForm): string | null {
  if (!form.name.trim()) return 'Give the account a name: connections refer to it by this name.'
  if (!form.account.trim()) return 'Enter the account as the domain knows it (its sAMAccountName, such as svc-etl).'
  if (!form.domain.trim()) return 'Enter the domain (such as corp.example.com).'
  if (!form.password) return 'Enter the account\'s password: it is used once to make the keys and is not kept.'
  return null
}

/** The line of an account's password expiry: none, a date, or that it has passed. */
export function kerberosExpiry(expires: string | null, now: Date = new Date()): string {
  if (!expires) return 'does not expire'
  return new Date(expires) <= now ? `expired ${expires.slice(0, 10)}: enter the new password` : `expires ${expires.slice(0, 10)}`
}
