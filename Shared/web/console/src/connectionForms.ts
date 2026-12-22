// The form of a connection per kind (Design: docs/integrations.md#the-form-of-a-connection): the fields a person fills for each kind the console keeps,
// each written into the `connection/2` file at its key. The form and the text editor show the same file: a field changes the text, a change of the text
// shows in the fields, and the server's loader stays the one that says what is wrong. A secret is never a field's value: the file holds its reference,
// and the value typed once goes to the console's secret store.
import { parseYaml, removeAt, setAt, type YamlPath } from '@dbdatakit/shell'
import type { OutsideKind, SecretReferences } from './outsideConnections'

/** What a field holds: text, a whole number, one of a list, a list of texts (one per line), true and false, or whether an optional secret is named (`reference`: ticked writes the secret's reference, unticked removes it). */
export type FieldType = 'text' | 'number' | 'select' | 'lines' | 'bool' | 'reference'

/** A field of a kind's form: where it is written in the file, its label, and what it takes. `when` shows it only while another field has one of the values given. */
export interface FormField {
  path: YamlPath
  label: string
  type: FieldType
  options?: string[]
  placeholder?: string
  hint?: string
  when?: { path: YamlPath; is: string[] }
  /** A boolean written only when it differs from this default (and removed when it is the default again). */
  defaultValue?: boolean
  /** For a `reference` field: the field the secret is kept under in the console's store. */
  field?: string
}

/** A secret a kind's form needs: the file's key for its reference and the field it is kept under in the console's store. Its value is typed under the form once the file is saved. */
export interface FormSecret { path: YamlPath; field: string; when?: { path: YamlPath; is: string[] } }

export interface KindForm { fields: FormField[]; secrets: FormSecret[] }

const HOST_KEYS: FormField = {
  path: ['file_server', 'host_keys'], label: 'Pinned host keys', type: 'lines', placeholder: 'SHA256:...',
  hint: 'One fingerprint per line. Press Test once with "Check the server against the pins" off, confirm the fingerprint it shows with the server\'s administrator, then pin it here and turn that off.',
}
const ACCEPT_ANY: FormField = { path: ['tls', 'verify'], label: 'Check the server against the pins', type: 'bool', defaultValue: true, hint: 'Off accepts any key or certificate, so Test can show the server\'s; turn it on once a pin is written.' }
const SSH_METHOD: FormField = { path: ['sign_in', 'method'], label: 'Sign in with', type: 'select', options: ['ssh_key', 'basic'], hint: 'ssh_key: a private key; basic: a password.' }
const USER: FormField = { path: ['sign_in', 'user'], label: 'User', type: 'text' }
const PASSPHRASE: FormField = { path: ['sign_in', 'passphrase_secret'], field: 'passphrase', label: 'The key has a passphrase', type: 'reference', when: { path: ['sign_in', 'method'], is: ['ssh_key'] } }
const PASSWORD = (when?: FormSecret['when']): FormSecret => ({ path: ['sign_in', 'password_secret'], field: 'password', when })

/** The form of OpenBao and HashiCorp Vault (one API): the address, the key-value engine, the namespace, how long a value is kept, and the sign-in. */
const OPENBAO_FORM: KindForm = {
  fields: [
    { path: ['endpoint'], label: 'Address of the vault', type: 'text', placeholder: 'https://vault.example.com:8200' },
    { path: ['vault', 'mount'], label: 'Key-value engine (version 2)', type: 'text', placeholder: 'secret' },
    { path: ['vault', 'namespace'], label: 'Namespace', type: 'text', hint: 'Only when the vault uses namespaces.' },
    { path: ['vault', 'cache'], label: 'Keep a value read for', type: 'text', placeholder: '5m', hint: 'In memory only: 90s, 5m, 2h (at most 24h), or off to read the vault every time.' },
    { path: ['sign_in', 'method'], label: 'Sign in with', type: 'select', options: ['approle', 'token', 'client_certificate'] },
    { path: ['sign_in', 'client_id'], label: 'Role id', type: 'text', when: { path: ['sign_in', 'method'], is: ['approle'] } },
    { path: ['sign_in', 'certificate_file'], label: 'Certificate file (PKCS#12) on the machine', type: 'text', when: { path: ['sign_in', 'method'], is: ['client_certificate'] } },
    { path: ['vault', 'role'], label: 'Certificate role', type: 'text', when: { path: ['sign_in', 'method'], is: ['client_certificate'] }, hint: 'Left out, the vault picks the role the certificate matches.' },
    { path: ['sign_in', 'certificate_password_secret'], field: 'certificate_password', label: 'The certificate has a password', type: 'reference', when: { path: ['sign_in', 'method'], is: ['client_certificate'] } },
  ],
  secrets: [
    { path: ['sign_in', 'client_secret_secret'], field: 'client_secret', when: { path: ['sign_in', 'method'], is: ['approle'] } },
    { path: ['sign_in', 'key_secret'], field: 'key', when: { path: ['sign_in', 'method'], is: ['token'] } },
  ],
}

/** The form of each kind that is filled field by field. The kinds left out (an API, a model provider, a report catalog, a webhook) are edited as text. */
export const KIND_FORMS: Partial<Record<OutsideKind, KindForm>> = {
  sftp: {
    fields: [
      { path: ['file_server', 'host'], label: 'Host', type: 'text', placeholder: 'files.example.com' },
      { path: ['file_server', 'port'], label: 'Port', type: 'number', placeholder: '22' },
      { path: ['file_server', 'root'], label: 'Folder', type: 'text', placeholder: '/upload', hint: 'Test lists this folder.' },
      USER, SSH_METHOD, PASSPHRASE, HOST_KEYS, ACCEPT_ANY,
    ],
    secrets: [
      { path: ['sign_in', 'private_key_secret'], field: 'private_key', when: { path: ['sign_in', 'method'], is: ['ssh_key'] } },
      PASSWORD({ path: ['sign_in', 'method'], is: ['basic'] }),
    ],
  },
  scp: {
    fields: [
      { path: ['file_server', 'host'], label: 'Host', type: 'text', placeholder: 'files.example.com' },
      { path: ['file_server', 'port'], label: 'Port', type: 'number', placeholder: '22' },
      { path: ['file_server', 'root'], label: 'Folder', type: 'text', placeholder: '/home/robot' },
      USER, SSH_METHOD, PASSPHRASE, HOST_KEYS, ACCEPT_ANY,
    ],
    secrets: [
      { path: ['sign_in', 'private_key_secret'], field: 'private_key', when: { path: ['sign_in', 'method'], is: ['ssh_key'] } },
      PASSWORD({ path: ['sign_in', 'method'], is: ['basic'] }),
    ],
  },
  ftps: {
    fields: [
      { path: ['file_server', 'host'], label: 'Host', type: 'text', placeholder: 'files.example.com' },
      { path: ['file_server', 'port'], label: 'Port', type: 'number', placeholder: '21' },
      { path: ['file_server', 'root'], label: 'Folder', type: 'text', placeholder: '/' },
      { path: ['file_server', 'ftps_mode'], label: 'TLS', type: 'select', options: ['explicit', 'implicit'] },
      { path: ['sign_in', 'method'], label: 'Sign in with', type: 'select', options: ['basic', 'none'] },
      { ...USER, when: { path: ['sign_in', 'method'], is: ['basic'] } },
      { path: ['file_server', 'certificate_sha256'], label: 'Pinned certificates (SHA-256)', type: 'lines', placeholder: '64 hex digits', hint: 'One per line: press Test, confirm the certificate it shows with the server\'s administrator, then pin it.' },
      ACCEPT_ANY,
    ],
    secrets: [PASSWORD({ path: ['sign_in', 'method'], is: ['basic'] })],
  },
  smb: {
    fields: [
      { path: ['file_server', 'host'], label: 'Server (its DNS name)', type: 'text', placeholder: 'fs01.corp.example.com' },
      { path: ['file_server', 'share'], label: 'Share', type: 'text', placeholder: 'data' },
      { path: ['file_server', 'root'], label: 'Folder', type: 'text', placeholder: '/incoming' },
    ],
    secrets: [],
  },
  s3: {
    fields: [
      { path: ['endpoint'], label: 'Address of the service', type: 'text', placeholder: 'https://s3.eu-west-1.amazonaws.com' },
      { path: ['object_store', 'bucket'], label: 'Bucket', type: 'text' },
      { path: ['object_store', 'prefix'], label: 'Folder (prefix)', type: 'text', placeholder: 'incoming/' },
      { path: ['object_store', 'region'], label: 'Region', type: 'text', placeholder: 'eu-west-1' },
      { path: ['object_store', 'path_style'], label: 'Path-style addresses (MinIO, Ceph)', type: 'bool', defaultValue: false },
      { path: ['sign_in', 'method'], label: 'Sign in with', type: 'select', options: ['access_key', 'none'], hint: 'none: a public bucket.' },
      { path: ['sign_in', 'user'], label: 'Access key id', type: 'text', when: { path: ['sign_in', 'method'], is: ['access_key'] } },
    ],
    secrets: [{ path: ['sign_in', 'password_secret'], field: 'password', when: { path: ['sign_in', 'method'], is: ['access_key'] } }],
  },
  'azure-blob': {
    fields: [
      { path: ['endpoint'], label: 'Address of the account', type: 'text', placeholder: 'https://myaccount.blob.core.windows.net' },
      { path: ['object_store', 'bucket'], label: 'Container', type: 'text' },
      { path: ['object_store', 'prefix'], label: 'Folder (prefix)', type: 'text', placeholder: 'incoming/' },
      { path: ['sign_in', 'method'], label: 'Sign in with', type: 'select', options: ['shared_key', 'sas_token', 'none'] },
      { path: ['sign_in', 'user'], label: 'Storage account', type: 'text', when: { path: ['sign_in', 'method'], is: ['shared_key'] } },
    ],
    secrets: [{ path: ['sign_in', 'key_secret'], field: 'key', when: { path: ['sign_in', 'method'], is: ['shared_key', 'sas_token'] } }],
  },
  openbao: OPENBAO_FORM,
  'hashicorp-vault': OPENBAO_FORM,
  'azure-key-vault': {
    fields: [
      { path: ['endpoint'], label: 'Address of the vault', type: 'text', placeholder: 'https://myvault.vault.azure.net' },
      { path: ['vault', 'cache'], label: 'Keep a value read for', type: 'text', placeholder: '5m', hint: 'In memory only: 90s, 5m, 2h (at most 24h), or off to read the vault every time.' },
      { path: ['sign_in', 'method'], label: 'Sign in with', type: 'select', options: ['oauth2_client_credentials', 'integrated'], hint: 'integrated: the managed identity of the machine, no secret.' },
      { path: ['sign_in', 'token_url'], label: 'Token address of the tenant', type: 'text', placeholder: 'https://login.microsoftonline.com/<tenant id>/oauth2/v2.0/token', when: { path: ['sign_in', 'method'], is: ['oauth2_client_credentials'] } },
      { path: ['sign_in', 'client_id'], label: 'Application (client) id', type: 'text', when: { path: ['sign_in', 'method'], is: ['oauth2_client_credentials'] } },
    ],
    secrets: [{ path: ['sign_in', 'client_secret_secret'], field: 'client_secret', when: { path: ['sign_in', 'method'], is: ['oauth2_client_credentials'] } }],
  },
  smtp: {
    fields: [
      { path: ['smtp', 'host'], label: 'Host', type: 'text', placeholder: 'smtp.example.com' },
      { path: ['smtp', 'port'], label: 'Port', type: 'number', placeholder: '587' },
      { path: ['smtp', 'tls'], label: 'Protection', type: 'select', options: ['starttls', 'implicit', 'none'], hint: 'none is allowed only to this machine.' },
      { path: ['smtp', 'sender'], label: 'Sender', type: 'text', placeholder: 'DbData <noreply@example.com>' },
      { path: ['sign_in', 'method'], label: 'Sign in with', type: 'select', options: ['basic', 'none'] },
      { ...USER, when: { path: ['sign_in', 'method'], is: ['basic'] } },
    ],
    secrets: [PASSWORD({ path: ['sign_in', 'method'], is: ['basic'] })],
  },
}

/** The form of a file's kind, or null when the kind is edited as text (or the file has no kind yet). A webhook (`http` with `webhook:`) is edited as text. */
export function formOf(kind: string | null): KindForm | null {
  return kind ? KIND_FORMS[kind as OutsideKind] ?? null : null
}

/** The kind the text says (`kind:`), or null while it does not parse. */
export function kindOfText(yaml: string): string | null {
  const v = parseYaml(yaml).value as Record<string, unknown> | undefined
  return typeof v?.kind === 'string' ? v.kind : null
}

function at(value: unknown, path: YamlPath): unknown {
  let node = value
  for (const key of path) {
    if (node === null || typeof node !== 'object') return undefined
    node = (node as Record<string | number, unknown>)[key]
  }
  return node
}

/** A field's value as the form shows it: text (a list one item per line, a boolean or a named secret `true`/`false`); empty when the file does not say. */
export function fieldValue(yaml: string, field: Pick<FormField, 'path' | 'type' | 'defaultValue'>): string {
  const v = at(parseYaml(yaml).value, field.path)
  if (field.type === 'lines') return Array.isArray(v) ? v.map(String).join('\n') : ''
  if (field.type === 'bool') return String(typeof v === 'boolean' ? v : field.defaultValue ?? false)
  if (field.type === 'reference') return String(typeof v === 'string' && v !== '')
  return v === undefined || v === null ? '' : String(v)
}

/** Whether a field or secret is shown now: always, or while the field it depends on has one of its values. */
export function shown(yaml: string, item: { when?: { path: YamlPath; is: string[] } }): boolean {
  return !item.when || item.when.is.includes(String(at(parseYaml(yaml).value, item.when.path) ?? ''))
}

/** The text without the key at the path, and without the section that held it when nothing else is left in it (`tls: {}`). */
function without(yaml: string, path: YamlPath): string {
  if (at(parseYaml(yaml).value, path) === undefined) return yaml
  const rest = removeAt(yaml, path)
  const parent = path.slice(0, -1)
  const left = at(parseYaml(rest).value, parent)
  return parent.length > 0 && left !== null && typeof left === 'object' && Object.keys(left).length === 0 ? removeAt(rest, parent) : rest
}

/**
 * The text with a field set to what was typed, then each secret of the form named or not as the fields now say (`withSecrets`). An empty field removes its key; a number is written as one; a list as one item
 * per non-empty line; a boolean only when it differs from its default. Throws when the text does not parse (the form is not shown then).
 */
export function withField(yaml: string, form: KindForm, field: FormField, typed: string, references: SecretReferences): string {
  const empty = typed.trim() === ''
  let next: string
  switch (field.type) {
    case 'number': next = empty ? without(yaml, field.path) : setAt(yaml, field.path, /^\d+$/.test(typed.trim()) ? Number(typed.trim()) : typed.trim()); break
    case 'lines': next = setAt(yaml, field.path, typed.split('\n').map((l) => l.trim()).filter((l) => l !== '')); break
    case 'bool': {
      const on = typed === 'true'
      next = field.defaultValue !== undefined && on === field.defaultValue ? without(yaml, field.path) : setAt(yaml, field.path, on)
      break
    }
    case 'reference': next = typed === 'true' && references[field.field ?? ''] ? setAt(yaml, field.path, references[field.field ?? '']) : without(yaml, field.path); break
    default: next = empty ? without(yaml, field.path) : setAt(yaml, field.path, typed)
  }
  return withSecrets(next, form, references)
}

/**
 * The text with each secret the form needs named by its reference in the console's store (`references`, as the server made them), and each one the fields no longer ask for removed: choosing `basic` in place of `ssh_key` writes
 * `password_secret` and takes `private_key_secret` (and a passphrase) out, as the loader allows only the keys of the method chosen. A reference the person wrote by hand (to another store) is kept.
 */
export function withSecrets(yaml: string, form: KindForm, references: SecretReferences): string {
  let next = yaml
  for (const s of form.secrets) {
    const has = at(parseYaml(next).value, s.path)
    if (shown(next, s)) { if ((typeof has !== 'string' || has === '') && references[s.field]) next = setAt(next, s.path, references[s.field]) }
    else next = without(next, s.path)
  }
  for (const f of form.fields) if (f.type === 'reference' && !shown(next, f)) next = without(next, f.path)
  return next
}
