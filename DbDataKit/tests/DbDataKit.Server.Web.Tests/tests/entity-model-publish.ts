import { expect, type APIRequestContext } from '@playwright/test'

// Publishes a master data model to a Gateway through the console's relay, as the signed-in administrator, in the calls a publishing service makes: the write
// login of the model's connection as a secret of the Gateway's group, the binding of that secret in production, a data source that refers to it, then the
// model naming that data source. The model's tables are made beforehand (`dbdatastore model create`).

/** What is published: the model's name and text, and the connection its tables are on with the login that writes them. */
export interface PublishedModel { name: string; text: string; connection: string; engine: string; login: string }

export async function publishEntityModel(request: APIRequestContext, gatewayId: string, model: PublishedModel) {
  const at = (route: string) => `/relay/${gatewayId}/api/v1/${route}`
  const call = async (method: 'GET' | 'PUT', route: string, data?: unknown) => {
    const answer = await request.fetch(at(route), { method, data })
    return { ok: answer.ok(), status: answer.status(), body: answer.ok() ? await answer.json() : await answer.text() }
  }
  const connection = encodeURIComponent(model.connection)
  const secret = await call('PUT', `secrets/${encodeURIComponent(model.connection + '-write')}`, { value: model.login })
  expect(secret.ok, `the secret: ${secret.status} ${JSON.stringify(secret.body)}`).toBe(true)
  const reference = secret.body.reference as string
  const slot = reference.startsWith('secret:') ? reference.slice('secret:'.length) : reference
  const bound = await call('PUT', `bindings/prod/data-source/${connection}`, { slots: { [slot]: slot } })
  expect(bound.ok, `the binding: ${bound.status} ${JSON.stringify(bound.body)}`).toBe(true)
  const existing = await call('GET', `data-sources/${connection}`)
  const source = `schema: connection/1\nname: ${model.connection}\nengine: ${model.engine}\nconnection_string_secret: '${reference}'\n`
  const written = await call('PUT', `data-sources/${connection}`, { text: source, expected_version: existing.ok ? existing.body.version : null })
  expect(written.ok, `the data source: ${written.status} ${JSON.stringify(written.body)}`).toBe(true)
  const held = await call('GET', `entity-models/${encodeURIComponent(model.name)}`)
  const published = await call('PUT', `entity-models/${encodeURIComponent(model.name)}`, { model: model.text, data_source: model.connection, expected_version: held.ok ? held.body.current_version : null })
  expect(published.ok, `the model: ${published.status} ${JSON.stringify(published.body)}`).toBe(true)
}
