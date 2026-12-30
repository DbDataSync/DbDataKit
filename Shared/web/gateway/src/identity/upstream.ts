import type { SettingsEdit, SettingsFields } from '../types'

/** The identity home's sign-ins from outside as the screen holds them: `identity.windows` and `identity.entra` of the Gateway's server.yaml. */
export interface UpstreamForm {
  windows: boolean
  kerberosAccount: string
  /** The domain controllers, separated by spaces or commas, each with a port if it has one. */
  controllers: string
  entra: boolean
  /** A tenant id or the tenant's issuer address. */
  tenant: string
  clientId: string
  clientSecret: string
  trustEmail: boolean
}

export const EMPTY_UPSTREAM: UpstreamForm = { windows: false, kerberosAccount: '', controllers: '', entra: false, tenant: '', clientId: '', clientSecret: '', trustEmail: false }

export function upstreamForm(fields: SettingsFields): UpstreamForm {
  const authority = fields['identity.entra.authority'] ?? ''
  const clientId = fields['identity.entra.clientId'] ?? ''
  const clientSecret = fields['identity.entra.clientSecret'] ?? ''
  return {
    windows: fields['identity.windows.enabled'] ?? false,
    kerberosAccount: fields['identity.windows.kerberosAccount'] ?? '',
    controllers: (fields['identity.windows.ldap'] ?? []).join(' '),
    entra: authority !== '' || clientId !== '' || clientSecret !== '',
    tenant: authority,
    clientId,
    clientSecret,
    trustEmail: fields['identity.entra.trustEmail'] ?? false,
  }
}

/** The issuer address for what was typed as the tenant: an address is kept, a tenant id or domain becomes Microsoft's v2.0 issuer for it. */
export function authorityOf(tenant: string): string {
  const typed = tenant.trim()
  return typed === '' || typed.includes('://') ? typed : `https://login.microsoftonline.com/${typed}/v2.0`
}

/** The change to server.yaml that turns what it holds (`saved`) into the form. */
export function upstreamEdit(form: UpstreamForm, saved: UpstreamForm): SettingsEdit {
  const set: Record<string, string | boolean> = {}
  const list: Record<string, string[]> = {}
  const remove: string[] = []
  const text = (path: string, value: string) => {
    if (value.trim() !== '') set[path] = value.trim()
    else remove.push(path)
  }
  if (form.windows) {
    set['identity.windows.enabled'] = true
    text('identity.windows.kerberosAccount', form.kerberosAccount)
    const controllers = form.controllers.split(/[\s,]+/).filter((c) => c !== '')
    if (controllers.length > 0) list['identity.windows.ldap'] = controllers
    else remove.push('identity.windows.ldap')
  } else if (saved.windows) {
    set['identity.windows.enabled'] = false
  }
  if (form.entra) {
    text('identity.entra.authority', authorityOf(form.tenant))
    text('identity.entra.clientId', form.clientId)
    text('identity.entra.clientSecret', form.clientSecret)
    if (form.trustEmail) set['identity.entra.trustEmail'] = true
    else remove.push('identity.entra.trustEmail')
  } else if (saved.entra) {
    remove.push('identity.entra')
  }
  return { set, list, remove }
}
