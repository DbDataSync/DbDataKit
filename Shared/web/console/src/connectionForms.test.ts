import { describe, expect, it } from 'vitest'
import { parseYaml } from '@dbdatakit/shell'
import { KIND_FORMS, fieldValue, formOf, kindOfText, shown, withField } from './connectionForms'
import { OUTSIDE_KINDS, type SecretReferences } from './outsideConnections'

// the references the server sends with a connection (ConsoleConnections.SecretReferencesOf); the form writes them as given
const refs = (name: string): SecretReferences => Object.fromEntries(['key', 'password', 'private_key', 'passphrase'].map((f) => [f, `secret:store:${name}:${f}`]))
const drop = refs('drop')

// the console's sftp template, as the server writes it
const SFTP = `schema: connection/2
kind: sftp
name: drop
file_server:
  host: files.example.com
  root: /upload
  # pin the server: press Test once with \`tls.verify: false\`, confirm the fingerprint it shows with the server's administrator, write it here and remove \`tls\`
  host_keys: []
tls:
  verify: false
sign_in:
  method: ssh_key
  user: robot
  private_key_secret: ${drop.private_key}
  # passphrase_secret: ${drop.passphrase}
`

const form = KIND_FORMS.sftp!
const field = (key: string) => form.fields.find((f) => f.path.join('.') === key)!
const value = (yaml: string) => parseYaml(yaml).value as Record<string, Record<string, unknown>>

describe('the form of a connection', () => {
  it('fills the sftp file field by field and keeps its comments', () => {
    let yaml = SFTP
    yaml = withField(yaml, form, field('file_server.host'), 'sftp.plant.example', drop)
    yaml = withField(yaml, form, field('file_server.port'), '13022', drop)
    yaml = withField(yaml, form, field('sign_in.user'), 'foo', drop)
    yaml = withField(yaml, form, field('file_server.host_keys'), 'SHA256:aaa\n\n SHA256:bbb ', drop)
    const v = value(yaml)
    expect(v.file_server).toEqual({ host: 'sftp.plant.example', port: 13022, root: '/upload', host_keys: ['SHA256:aaa', 'SHA256:bbb'] })
    expect(v.sign_in.user).toBe('foo')
    expect(yaml).toContain('# pin the server')
    expect(fieldValue(yaml, field('file_server.host_keys'))).toBe('SHA256:aaa\nSHA256:bbb')
    expect(fieldValue(yaml, field('file_server.port'))).toBe('13022')
  })

  it('turning the check of the host key back on removes the tls section instead of writing the default', () => {
    expect(fieldValue(SFTP, field('tls.verify'))).toBe('false')
    const yaml = withField(SFTP, form, field('tls.verify'), 'true', drop)
    expect(value(yaml).tls).toBeUndefined()
    expect(fieldValue(yaml, field('tls.verify'))).toBe('true')
    expect(value(withField(yaml, form, field('tls.verify'), 'false', drop)).tls).toEqual({ verify: false })
  })

  it('an emptied field removes its key, so the loader default applies', () => {
    const yaml = withField(withField(SFTP, form, field('file_server.port'), '22', drop), form, field('file_server.port'), '', drop)
    expect('port' in value(yaml).file_server).toBe(false)
  })

  it('choosing a password in place of a key names the password secret and takes the key and its passphrase out', () => {
    const withPassphrase = withField(SFTP, form, field('sign_in.passphrase_secret'), 'true', drop)
    expect(value(withPassphrase).sign_in.passphrase_secret).toBe(drop.passphrase)
    const yaml = withField(withPassphrase, form, field('sign_in.method'), 'basic', drop)
    expect(value(yaml).sign_in).toEqual({ method: 'basic', user: 'robot', password_secret: drop.password })
    expect(shown(yaml, field('sign_in.passphrase_secret'))).toBe(false)
    const back = withField(yaml, form, field('sign_in.method'), 'ssh_key', drop)
    expect(value(back).sign_in).toEqual({ method: 'ssh_key', user: 'robot', private_key_secret: drop.private_key })
  })

  it('keeps a reference written by hand to another store', () => {
    const own = SFTP.replace(drop.private_key, 'env:SFTP_KEY')
    expect(value(withField(own, form, field('sign_in.user'), 'foo', drop)).sign_in.private_key_secret).toBe('env:SFTP_KEY')
  })

  it('has a form for each kind but the ones edited as text, and every field it writes is a key of the kind', () => {
    expect(Object.keys(KIND_FORMS).filter((k) => !(OUTSIDE_KINDS as readonly string[]).includes(k))).toEqual([])
    expect(formOf('http')).toBeNull()
    expect(formOf('sftp')).toBe(form)
    expect(kindOfText(SFTP)).toBe('sftp')
    expect(kindOfText('kind: [')).toBeNull()
  })

  it('edits each vault kind with a form that keeps no secret: OpenBao names its zone', () => {
    // no vault form asks for a secret: services sign in with their suite certificates or their managed identity
    for (const kind of ['openbao', 'hashicorp-vault', 'azure-key-vault'] as const) expect(formOf(kind)!.secrets).toEqual([])
    expect(formOf('openbao')!.fields.map((f) => f.path.join('.'))).toContain('vault.zone')
    expect(formOf('hashicorp-vault')!.fields.map((f) => f.path.join('.'))).not.toContain('vault.zone')
    expect(formOf('azure-key-vault')!.fields.map((f) => f.path.join('.'))).not.toContain('sign_in.token_url')
  })

  it('a field of a select shows only its options and a dependent field follows it', () => {
    const smtp = KIND_FORMS.smtp!
    const user = smtp.fields.find((f) => f.path.join('.') === 'sign_in.user')!
    const yaml = 'schema: connection/2\nkind: smtp\nname: mail\nsmtp:\n  host: smtp.example.com\n  sender: noreply@example.com\nsign_in:\n  method: none\n'
    expect(shown(yaml, user)).toBe(false)
    const basic = withField(yaml, smtp, smtp.fields.find((f) => f.path.join('.') === 'sign_in.method')!, 'basic', refs('mail'))
    expect(shown(basic, user)).toBe(true)
    expect(value(basic).sign_in.password_secret).toBe(refs('mail').password)
  })
})
