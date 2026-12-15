import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it } from 'vitest'
import { checkWords, HostServicesView, type HostServiceRow, type HostServicesData } from './HostServices'

const row = (over: Partial<HostServiceRow>): HostServiceRow => ({ service: 'runner', image: null, digest: null, status: 'running', containerState: 'running', health: 'healthy', problem: null, ...over })

const refused = "The gateway's host folder /var/lib/dbdatakit/services/gateway has mode 0777, which lets other accounts write in it"
const data: HostServicesData = {
  underHost: true,
  problem: null,
  services: [
    row({ service: 'console', image: 'ghcr.io/example/dbdatakit-console@sha256:11aa', digest: 'sha256:11aa' }),
    row({ service: 'gateway', image: 'ghcr.io/example/dbdatakit-gateway@sha256:22bb', digest: 'sha256:22bb', status: 'refused', containerState: null, health: null, problem: refused }),
    row({ service: 'runner', image: 'ghcr.io/example/dbdatakit-runner@sha256:33cc', digest: 'sha256:33cc', status: 'unhealthy', health: 'unhealthy' }),
  ],
}

const html = (d: HostServicesData | undefined) => renderToStaticMarkup(<HostServicesView data={d} />)

describe('what the host runs', () => {
  it('lists each service with its digest, its state and a refused folder', () => {
    const text = html(data)

    expect(text).toContain('data-service="console"')
    expect(text).toContain('sha256:11aa')
    expect(text).toContain('data-service="gateway" data-status="refused"')
    expect(text).toContain('/var/lib/dbdatakit/services/gateway has mode 0777, which lets other accounts write in it')
    expect(text).toContain('data-service="runner" data-status="unhealthy"')
  })

  it('changes nothing: it has no button, field or form', () => {
    const text = html(data)

    expect(text).not.toContain('<button')
    expect(text).not.toContain('<input')
    expect(text).not.toContain('<form')
  })

  it('says so when the console runs outside a host', () => {
    expect(html({ underHost: false, problem: null, services: [] })).toContain('data-testid="host-services-outside"')
  })

  it('names why the host could not be asked', () => {
    const text = html({ underHost: true, problem: 'the endpoint did not answer', services: [] })

    expect(text).toContain('data-testid="host-services-problem"')
    expect(text).not.toContain('host-services-table')
  })

  it('says the checks passed once the host started the container', () => {
    expect(checkWords(row({}))).toBe('passed')
    expect(checkWords(row({ containerState: null }))).toBe('not checked yet')
    expect(checkWords(row({ problem: refused }))).toBe(refused)
  })
})
